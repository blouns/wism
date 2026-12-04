using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Wism.Client.AI.Framework;
using Wism.Client.AI.Tactical;
using Wism.Client.Commands;
using Wism.Client.Core;
using Wism.Client.Core.Armies.TerrainTraversalStrategies;
using Wism.Client.Data;
using Wism.Client.Diagnostics;
using Wism.Client.Factories;
using Wism.Client.MapObjects;
using Wism.Client.Modules.Infos;
using Wism.Client.Pathing;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.AI;

[TestFixture, NonParallelizable]
public sealed class CaptureBlockerProbeTests
{
    [TestCase(false, false, false)]
    [TestCase(false, true, false)]
    [TestCase(true, false, false)]
    [TestCase(true, true, false)]
    [TestCase(false, false, true)]
    public void CaptureBids_ElideOnlyImpossibleAdjacentBlockerProbe_PreserveFullPayloadAndState(
        bool adjacentEnemy, bool mixedStack, bool customTraversal)
    {
        var priorDirectory = Environment.CurrentDirectory;
        var priorProbe = PerformanceProbe.Current;
        try
        {
            Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
            var controllers = TestUtilities.CreateControllerProvider();
            TestUtilities.NewGame(controllers, TestUtilities.DefaultTestWorld);
            var map = World.Current.Map;
            var player = Game.Current.GetCurrentPlayer();
            player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), map[3, 4]);
            if (mixedStack)
                player.ConscriptArmy(ArmyInfo.GetArmyInfo("HeavyInfantry"), map[3, 4]);
            if (adjacentEnemy)
            {
                var enemy = Game.Current.Players[1].ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), map[2, 4]);
                Assert.That(enemy.Tile, Is.SameAs(map[2, 4]));
                Assert.That(map[3, 4].IsNeighbor(enemy.Tile), Is.True);
            }
            Game.Current.PathingStrategy = new DijkstraPathingStrategy();
            if (customTraversal)
                ((CompositeTraversalStrategy)Game.Current.TraversalStrategy).Strategies[0] = new CustomTraversal();
            var state = State();
            var reference = Plan(scoped: false);
            var candidate = Plan(scoped: true);
            Assert.That(JToken.DeepEquals(reference.Bids, candidate.Bids), Is.True);
            Assert.That(JToken.DeepEquals(reference.Commands, candidate.Commands), Is.True,
                "Ordered command payloads include routes, IDs, targets and flags.");
            Assert.That(JToken.DeepEquals(state, State()), Is.True,
                "Neither planning arm may mutate world, units, RNG or collection order.");
            Assert.That(reference.BidQueries, Is.GreaterThan(0));
            if (adjacentEnemy || customTraversal)
                Assert.That(candidate.BidQueries, Is.EqualTo(reference.BidQueries),
                    "Adjacent enemies and unknown traversal strategies must preserve the combat probe.");
            else
                Assert.That(candidate.BidQueries, Is.LessThan(reference.BidQueries),
                    "No enemy in the nine-grid makes the extra combat query irrelevant.");
            TestContext.Progress.WriteLine($"CAPTURE_BLOCKER_PROBE adjacent={adjacentEnemy} mixed={mixedStack} " +
                $"referenceBidQueries={reference.BidQueries} candidateBidQueries={candidate.BidQueries}");
        }
        finally
        {
            PerformanceProbe.Current = priorProbe;
            Environment.CurrentDirectory = priorDirectory;
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void CombatProbeGuard_CustomNeutralTileArmy_PreservesOriginalProbe(bool visitor)
    {
        var priorDirectory = Environment.CurrentDirectory;
        var priorProbe = PerformanceProbe.Current;
        try
        {
            Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
            var controllers = TestUtilities.CreateControllerProvider();
            TestUtilities.NewGame(controllers, TestUtilities.DefaultTestWorld);
            var map = World.Current.Map;
            Game.Current.GetCurrentPlayer().ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), map[3, 4]);
            Game.Current.PathingStrategy = new DijkstraPathingStrategy();

            // Neutral map residents are not in Game.Players; place one directly like a map-authored resident.
            var tile = map[13, 6];
            Assert.That(tile.Armies, Is.Null);
            Assert.That(tile.VisitingArmies, Is.Null);
            var custom = new CustomFloatArmy
            {
                Id = 900001, Info = ArmyInfo.GetArmyInfo("LightInfantry"), Player = Player.GetNeutralPlayer(),
                Strength = 3, MovesRemaining = 0, Tile = tile
            };
            var list = new List<Army> { custom };
            if (visitor) tile.VisitingArmies = list;
            else tile.Armies = list;

            Assert.That(Guard(map[3, 4]), Is.False, "Any custom tile army must disable the elision.");
            var reference = Direct(map[3, 4], map[9, 5], scoped: false);
            var candidate = Direct(map[3, 4], map[9, 5], scoped: true);
            Assert.That(reference.Queries, Is.EqualTo(2));
            Assert.That(candidate.Queries, Is.EqualTo(reference.Queries), "The original combat probe must run.");
            Assert.That(candidate.Blocker, Is.SameAs(reference.Blocker));
            Assert.That(candidate.Path, Is.EqualTo(reference.Path));

            var unscoped = Plan(scoped: false);
            var scoped = Plan(scoped: true);
            Assert.That(JToken.DeepEquals(unscoped.Bids, scoped.Bids), Is.True);
            Assert.That(JToken.DeepEquals(unscoped.Commands, scoped.Commands), Is.True);
            Assert.That(visitor ? tile.VisitingArmies : tile.Armies, Does.Contain(custom));
        }
        finally
        {
            PerformanceProbe.Current = priorProbe;
            Environment.CurrentDirectory = priorDirectory;
        }
    }

    [TestCase("dead")]
    [TestCase("null")]
    [TestCase("empty")]
    public void CombatProbeGuard_DirtyTileCollection_PreservesProbeWithoutPruning(string dirt)
    {
        var priorDirectory = Environment.CurrentDirectory;
        var priorProbe = PerformanceProbe.Current;
        try
        {
            Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
            var controllers = TestUtilities.CreateControllerProvider();
            TestUtilities.NewGame(controllers, TestUtilities.DefaultTestWorld);
            var map = World.Current.Map;
            Game.Current.GetCurrentPlayer().ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), map[3, 4]);
            Game.Current.PathingStrategy = new DijkstraPathingStrategy();
            var tile = map[11, 6];
            Assert.That(tile.Armies, Is.Null);
            Assert.That(tile.VisitingArmies, Is.Null);
            var dead = ArmyFactory.CreateArmy(Player.GetNeutralPlayer(), ArmyInfo.GetArmyInfo("LightInfantry"));
            dead.IsDead = true;
            dead.Tile = tile;

            // Built-in HasArmies/HasVisitingArmies prune these states, so pathing may clean them.
            // Re-dirty before every arm; the guard itself must leave them byte-for-byte alone.
            List<Army> Dirty()
            {
                tile.Armies = null;
                tile.VisitingArmies = null;
                var list = dirt == "empty" ? new List<Army>() : new List<Army> { dirt == "dead" ? dead : null };
                if (dirt == "null") tile.VisitingArmies = list;
                else tile.Armies = list;
                return list;
            }

            var dirty = Dirty();
            var before = dirty.ToList();
            Assert.That(Guard(map[3, 4]), Is.False, "Dirty collections must disable the elision.");
            Assert.That(dirt == "null" ? tile.VisitingArmies : tile.Armies, Is.SameAs(dirty),
                "The guard must not prune or null out the collection.");
            Assert.That(dirty.Count, Is.EqualTo(before.Count));
            Assert.That(dirty, Is.EqualTo(before));

            Dirty();
            var reference = Direct(map[3, 4], map[9, 5], scoped: false);
            Dirty();
            var candidate = Direct(map[3, 4], map[9, 5], scoped: true);
            Assert.That(reference.Queries, Is.EqualTo(2));
            Assert.That(candidate.Queries, Is.EqualTo(reference.Queries), "The original combat probe must run.");
            Assert.That(candidate.Blocker, Is.SameAs(reference.Blocker));
            Assert.That(candidate.Path, Is.EqualTo(reference.Path));
        }
        finally
        {
            PerformanceProbe.Current = priorProbe;
            Environment.CurrentDirectory = priorDirectory;
        }
    }

    [Test]
    public void CombatProbeGuard_CleanBuiltInWorld_ElidesWithoutMutationAndSameDecision()
    {
        var priorDirectory = Environment.CurrentDirectory;
        var priorProbe = PerformanceProbe.Current;
        try
        {
            Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
            var controllers = TestUtilities.CreateControllerProvider();
            TestUtilities.NewGame(controllers, TestUtilities.DefaultTestWorld);
            var map = World.Current.Map;
            Game.Current.GetCurrentPlayer().ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), map[3, 4]);
            Game.Current.PathingStrategy = new DijkstraPathingStrategy();

            var before = TileCollections(map);
            Assert.That(Guard(map[3, 4]), Is.True, "A clean built-in world without adjacent enemies may elide.");
            Assert.That(TileCollections(map), Is.EqualTo(before), "The guard must not mutate tile collections.");

            var reference = Direct(map[3, 4], map[9, 5], scoped: false);
            var candidate = Direct(map[3, 4], map[9, 5], scoped: true);
            Assert.That(reference.Queries, Is.EqualTo(2));
            Assert.That(candidate.Queries, Is.EqualTo(1));
            Assert.That(reference.Blocker, Is.Null);
            Assert.That(candidate.Blocker, Is.Null);
            Assert.That(candidate.Path, Is.EqualTo(reference.Path));
        }
        finally
        {
            PerformanceProbe.Current = priorProbe;
            Environment.CurrentDirectory = priorDirectory;
        }
    }

    private static CaptureModule NewCapture()
    {
        var controllers = TestUtilities.CreateControllerProvider();
        return new CaptureModule(controllers.ArmyController, controllers.CityController,
            TestUtilities.CreateLogFactory().CreateLogger());
    }

    private static IDisposable BeginScope(CaptureModule capture)
    {
        var method = typeof(CaptureModule).GetMethod("BeginDecisionPaths", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(method, Is.Not.Null);
        var scope = (IDisposable)method.Invoke(capture, null);
        Assert.That(scope, Is.Not.Null);
        return scope;
    }

    private static bool Guard(Tile source)
    {
        var capture = NewCapture();
        var method = typeof(CaptureModule).GetMethod("CanElideCombatProbe", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(method, Is.Not.Null);
        using (BeginScope(capture))
            return (bool)method.Invoke(capture, new object[] { new List<Army>(source.Armies) });
    }

    private static DirectResult Direct(Tile source, Tile destination, bool scoped)
    {
        var capture = NewCapture();
        var method = typeof(CaptureModule).GetMethod("FindEnemyBlockerOnRoute", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(method, Is.Not.Null);
        var probe = new PerformanceProbe(_ => { });
        PerformanceProbe.Current = probe;
        using (scoped ? BeginScope(capture) : null)
        {
            var args = new object[] { new List<Army>(source.Armies), destination, null };
            var blocker = (Tile)method.Invoke(capture, args);
            return new DirectResult
            {
                Queries = probe.PathQueries, Blocker = blocker,
                Path = ((IList<Tile>)args[2])?.ToList()
            };
        }
    }

    private static List<object> TileCollections(Tile[,] map)
    {
        var result = new List<object>();
        foreach (var tile in map)
        {
            result.Add(tile.Armies);
            result.Add(tile.Armies?.Count ?? -1);
            result.Add(tile.VisitingArmies);
            result.Add(tile.VisitingArmies?.Count ?? -1);
        }

        return result;
    }

    private static Result Plan(bool scoped)
    {
        var controllers = TestUtilities.CreateControllerProvider();
        var capture = new CaptureModule(controllers.ArmyController, controllers.CityController,
            TestUtilities.CreateLogFactory().CreateLogger());
        var probe = new PerformanceProbe(_ => { });
        PerformanceProbe.Current = probe;
        var method = typeof(CaptureModule).GetMethod("BeginDecisionPaths", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(method, Is.Not.Null);
        using (scoped ? (IDisposable)method.Invoke(capture, null) : null)
        {
            var bids = capture.GenerateBids(World.Current).ToList();
            Assert.That(bids, Is.Not.Empty, "Fixture must plan real nonadjacent city pressure.");
            var queries = probe.PathQueries;
            var commands = new List<ICommandAction>();
            foreach (var bid in bids) commands.AddRange(capture.GenerateCommands(bid.Armies, World.Current));
            Assert.That(commands, Is.Not.Empty);
            var concrete = commands.Cast<Command>().ToList();
            var persisted = CommandPersistence.SnapshotCommands(concrete);
            return new Result
            {
                BidQueries = queries,
                Bids = JToken.FromObject(bids.Select(bid => new
                {
                    bid.Utility, Armies = bid.Armies.Select(army => army.Id).ToArray(),
                    Metadata = bid is IStrategicBidMetadata metadata ? new
                    {
                        metadata.ObjectiveKind, metadata.TargetCityShortName, metadata.TargetLocationShortName,
                        metadata.TargetX, metadata.TargetY, metadata.Reason
                    } : null
                })),
                Commands = JToken.FromObject(concrete.Select((command, i) => new
                {
                    Type = command.GetType().FullName, State = persisted[i]
                }))
            };
        }
    }

    private static JObject State()
    {
        var state = JObject.FromObject(GamePersistance.SnapshotGame(Game.Current));
        state.Remove("Timestamp");
        return state;
    }

    private sealed class Result
    {
        internal long BidQueries;
        internal JToken Bids, Commands;
    }

    private sealed class DirectResult
    {
        internal long Queries;
        internal Tile Blocker;
        internal List<Tile> Path;
    }

    private sealed class CustomTraversal : StandardTraversalStrategy { }

    private sealed class CustomFloatArmy : Army
    {
        public override bool CanFloat => base.CanFloat;
    }
}
