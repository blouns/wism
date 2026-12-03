using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Wism.Client.AI.Framework;
using Wism.Client.AI.Strategic;
using Wism.Client.AI.Tactical;
using Wism.Client.Commands;
using Wism.Client.Commands.Armies;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.Data;
using Wism.Client.Data.Entities;
using Wism.Client.Diagnostics;
using Wism.Client.Factories;
using Wism.Client.MapObjects;
using Wism.Client.Modules.Infos;
using Wism.Client.Pathing;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.AI;

// Source-only focused integration pilot. Real AiController allocation/planning scope;
// Capture-only module list intentionally isolates this hypothesis from policy changes.
// No commands execute and no timing/adoption claim follows from this test alone.
[TestFixture, NonParallelizable]
public class CapturePlanningQueryTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void ExactPlanningStatePreservesCommandsAndRngAndReportsUnderlyingQueries(bool mixedStack)
    {
        var priorDirectory = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
            var controllers = TestUtilities.CreateControllerProvider();
            Assert.That(TestUtilities.NewGame(controllers, TestUtilities.DefaultTestWorld),
                Is.EqualTo(ActionState.Succeeded));
            // Data/UnitTestWorld supplies lengths 39x17 despite the fields being named UpperBound.
            var map = World.Current.Map;
            Assert.That(map.GetLength(0), Is.EqualTo(39));
            Assert.That(map.GetLength(1), Is.EqualTo(17));
            var player = Game.Current.GetCurrentPlayer();
            var origin = map[3, 4];
            Assert.That(origin.City.ShortName, Is.EqualTo("Marthos"));
            Assert.That(origin.City.Player, Is.SameAs(player));
            Assert.That(map[7, 4].City.ShortName, Is.EqualTo("BanesCitadel"));
            Assert.That(player.GetArmies(), Is.Empty);
            player.IsHuman = false;
            player.AiDifficulty = AiDifficultyTier.Lord;
            var light = player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), origin);
            Assert.That(light.Tile, Is.SameAs(origin));
            Assert.That(light.MovesRemaining, Is.GreaterThan(0));
            if (mixedStack)
            {
                var heavy = player.ConscriptArmy(ArmyInfo.GetArmyInfo("HeavyInfantry"), origin);
                Assert.That(heavy.Tile, Is.SameAs(origin));
                Assert.That(origin.GetAllArmies().Select(a => a.Id), Is.EqualTo(new[] { light.Id, heavy.Id }));
            }
            Game.Current.PathingStrategy = new DijkstraPathingStrategy();
            Assert.That(Game.Current.Random, Is.InstanceOf<DeterministicRandom>());
            var frozen = JsonConvert.SerializeObject(GamePersistance.SnapshotGame(Game.Current));
            var baseline = Plan(frozen, cached: false);
            var candidate = Plan(frozen, cached: true);
            Assert.That(JToken.DeepEquals(baseline.Commands, candidate.Commands), Is.True,
                "Ordered command type/player/army IDs/targets/route tiles/capacity flags must match");
            Assert.That(JToken.DeepEquals(baseline.Bids, candidate.Bids), Is.True,
                "Accepted bid order, army order, scores and targets must match");
            Assert.That(JToken.DeepEquals(baseline.Traces, candidate.Traces), Is.True);
            Assert.That(JToken.DeepEquals(baseline.After, candidate.After), Is.True,
                "Full post-planning snapshot and RNG must match; only Timestamp excluded");
            Assert.That(baseline.Queries, Is.GreaterThan(0), "Missing routing coverage");
            var saved = baseline.Queries - candidate.Queries;
            var reduction = (double)saved / baseline.Queries;
            TestContext.Progress.WriteLine("CAPTURE_QUERY_PILOT " + JsonConvert.SerializeObject(new {
                Fixture = mixedStack ? "mixed-original-order" : "single-army-positive-control",
                BaselineQueries = baseline.Queries, CandidateQueries = candidate.Queries,
                SavedQueries = saved, ReductionFraction = reduction,
                Verdict = reduction < 0.10 ? "reject-negligible-reuse-on-this-fixture" : "query-reuse-demonstrated-not-timed",
                Commands = baseline.Commands.Count(), OrderedCommandsAndRngEqual = true,
                Scope = "Capture-only real AiController; no execution/native/400-army claim"
            }));
            Assert.That(candidate.Queries, Is.LessThanOrEqualTo(baseline.Queries));
            if (!mixedStack)
                Assert.That(saved, Is.GreaterThan(0),
                    "Positive control must prove the actual AiController scope reuses bid-to-command queries");
        }
        finally { Environment.CurrentDirectory = priorDirectory; }
    }

    private static Result Plan(string frozen, bool cached)
    {
        var expected = JsonConvert.DeserializeObject<GameEntity>(frozen);
        GameFactory.Load(expected); // Public normal load; never restore private order fields.
        var before = Snapshot();
        Assert.That(JToken.DeepEquals(Normalize(expected), before), Is.True,
            "Normal load must preserve the entire frozen state before installing the reference adapter");
        var router = new DijkstraPathingStrategy();
        // Exact delegation changes only type identity, bypassing BeginDecisionPaths' custom-strategy guard.
        // It does not approximate routes, consume RNG, or replace any game-state field besides pathing.
        Game.Current.PathingStrategy = cached ? router : new UncachedDijkstra(router);
        var controllers = TestUtilities.CreateControllerProvider();
        var logger = TestUtilities.CreateLogFactory().CreateLogger();
        var capture = new CaptureModule(controllers.ArmyController, controllers.CityController, logger);
        var strategic = new SimpleStrategicModule();
        var planner = new AiController(strategic, new List<ITacticalModule> { capture });
        var previousProbe = PerformanceProbe.Current;
        var probe = new PerformanceProbe(_ => { });
        List<ICommandAction> commands;
        try
        {
            PerformanceProbe.Current = probe;
            commands = planner.ExecuteTurnAndReturnCommands(World.Current);
        }
        finally
        {
            PerformanceProbe.Current = previousProbe;
            Game.Current.PathingStrategy = router; // Remove only the test adapter before snapshot comparison.
        }
        var after = Snapshot();
        Assert.That(JToken.DeepEquals(before, after), Is.True,
            "Planning must not change the frozen world or RNG");
        var scopeField = typeof(CaptureModule).GetField("decisionPaths", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(scopeField, Is.Not.Null, "Candidate scope integration is required");
        Assert.That(scopeField.GetValue(capture), Is.Null, "The path cache must be disposed before command execution");
        Assert.That(commands.OfType<MoveOnceCommand>().Any(), Is.True, "Must actually plan Capture travel");
        Assert.That(commands.All(c => c is SelectArmyCommand || c is MoveOnceCommand || c is DeselectArmyCommand),
            Is.True, "Unexpected command needs an explicit fixture review, not lossy serialization");
        Assert.That(planner.LastDecisionTraces.Any(t => t.ModuleName == nameof(CaptureModule) && t.Outcome == "executed"),
            Is.True);
        var persisted = CommandPersistence.SnapshotCommands(commands.Cast<Command>().ToList());
        var exactCommands = JToken.FromObject(commands.Select((c, index) => new {
            Type = c.GetType().FullName, State = persisted[index]
        }).ToArray());
        var bids = JToken.FromObject(strategic.GetAcceptedBids().Select(b => new {
            Module = b.Module.GetType().FullName, b.Utility,
            ArmyIds = b.Armies.Select(a => a.Id).ToArray(),
            Metadata = b is IStrategicBidMetadata metadata ? new {
                metadata.ObjectiveKind,
                metadata.TargetCityShortName,
                metadata.TargetLocationShortName,
                metadata.TargetX,
                metadata.TargetY,
                metadata.Reason
            } : null
        }).ToArray());
        return new Result { Commands = exactCommands, Bids = bids,
            Traces = JToken.FromObject(planner.LastDecisionTraces), After = after, Queries = probe.PathQueries };
    }

    private static JObject Snapshot() => Normalize(GamePersistance.SnapshotGame(Game.Current));
    private static JObject Normalize(GameEntity snapshot)
    {
        var value = JObject.FromObject(snapshot);
        value.Remove("Timestamp");
        return value;
    }

    private sealed class Result
    {
        internal JToken Commands, Bids, Traces, After;
        internal long Queries;
    }

    private sealed class UncachedDijkstra : IPathingStrategy
    {
        private readonly DijkstraPathingStrategy inner;
        internal UncachedDijkstra(DijkstraPathingStrategy inner) { this.inner = inner; }
        public void FindShortestRoute(Tile[,] map, List<Army> armies, Tile target,
            out IList<Tile> fastestRoute, out float distance, bool ignoreClan = false)
            => inner.FindShortestRoute(map, armies, target, out fastestRoute, out distance, ignoreClan);
    }
}
