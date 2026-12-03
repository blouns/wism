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
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;
using Wism.Client.Pathing;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.AI;

// Four additional source-only cases. The original seven wrapper/two planning cases stay unchanged.
[TestFixture, NonParallelizable]
public class CaptureCacheLifetimeTests
{
    private ControllerProvider controllers;
    private Army army;
    private List<Army> stack;
    private Tile[,] map;
    private PerformanceProbe probe, priorProbe;
    private string priorDirectory;

    [SetUp]
    public void SetUp()
    {
        priorDirectory = Environment.CurrentDirectory;
        priorProbe = PerformanceProbe.Current;
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        controllers = TestUtilities.CreateControllerProvider();
        Assert.That(TestUtilities.NewGame(controllers, TestUtilities.DefaultTestWorld), Is.EqualTo(ActionState.Succeeded));
        map = World.Current.Map;
        Assert.That((map.GetLength(0), map.GetLength(1)), Is.EqualTo((39, 17)));
        var player = Game.Current.GetCurrentPlayer();
        Assert.That(player.GetArmies(), Is.Empty);
        army = player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), map[3, 4]);
        Assert.That(army.Tile, Is.SameAs(map[3, 4]));
        stack = new List<Army> { army };
        Game.Current.PathingStrategy = new DijkstraPathingStrategy();
        probe = new PerformanceProbe(_ => { });
        PerformanceProbe.Current = probe;
    }

    [TearDown]
    public void TearDown()
    {
        PerformanceProbe.Current = priorProbe;
        Environment.CurrentDirectory = priorDirectory;
    }

    [TestCase(false)]
    [TestCase(true)]
    public void EmptyAndStartAtGoalRoutesKeepExactDijkstraResult(bool startAtGoal)
    {
        var destination = startAtGoal ? army.Tile : map[1, 4];
        if (!startAtGoal)
        {
            Assert.That(destination.Terrain.ShortName, Is.EqualTo("Water"));
            Assert.That(destination.CanTraverseHere(stack), Is.False);
        }
        new DijkstraPathingStrategy().FindShortestRoute(map, stack, destination, out var expected, out var cost);
        if (startAtGoal)
        {
            Assert.That(expected, Is.EqualTo(new[] { army.Tile }));
            Assert.That(cost, Is.Zero);
        }
        else
        {
            Assert.That(expected, Is.Empty);
            Assert.That(cost, Is.EqualTo((float)int.MaxValue));
        }
        var cache = NewWrapper();
        probe.ResetPaths();
        using ((IDisposable)cache)
        {
            for (var repeat = 0; repeat < 2; repeat++)
            {
                cache.FindShortestRoute(map, stack, destination, out var actual, out var actualCost);
                Assert.That(actual, Is.EqualTo(expected));
                Assert.That(actualCost, Is.EqualTo(cost));
            }
            Assert.That(probe.PathQueries, Is.EqualTo(1));
        }
    }

    [Test]
    public void ExceptionAfterCaptureBiddingDisposesActualScopeAndAllowsAnotherDecision()
    {
        var capture = Capture();
        var fault = new ThrowAfterCapture(() => {
            var active = ScopeField().GetValue(capture) as IPathingStrategy;
            Assert.That(active, Is.Not.Null, "The real AiController must have entered the Capture scope");
            Assert.That(probe.PathQueries, Is.GreaterThan(0), "Capture must perform real queries before the injected fault");
            return active;
        });
        var planner = new AiController(new SimpleStrategicModule(), new List<ITacticalModule> { capture, fault });
        var error = Assert.Throws<InvalidOperationException>(() => planner.ExecuteTurnAndReturnCommands(World.Current));
        Assert.That(error.Message, Is.EqualTo("injected-after-capture-bidding"));
        Assert.That(ScopeField().GetValue(capture), Is.Null);
        Assert.That(fault.Observed, Is.Not.Null);
        Assert.Throws<ObjectDisposedException>(() => fault.Observed.FindShortestRoute(
            map, stack, map[7, 4], out _, out _));
        fault.Enabled = false;
        probe.ResetPaths();
        var commands = planner.ExecuteTurnAndReturnCommands(World.Current);
        Assert.That(commands.OfType<MoveOnceCommand>().Any(), Is.True);
        Assert.That(probe.PathQueries, Is.GreaterThan(0), "The next decision must compute fresh paths");
        Assert.That(ScopeField().GetValue(capture), Is.Null);
    }

    [Test]
    public void MovementAndTerrainChangeBetweenDecisionsRecomputeAndMatchUncachedPlanning()
    {
        var capture = Capture();
        var planner = new AiController(new SimpleStrategicModule(), new List<ITacticalModule> { capture });
        var first = planner.ExecuteTurnAndReturnCommands(World.Current);
        var originalMove = first.OfType<MoveOnceCommand>().Single();
        Assert.That(probe.PathQueries, Is.GreaterThan(0));
        Assert.That(ScopeField().GetValue(capture), Is.Null);
        var destination = map[2, 4];
        Assert.That(destination.City == null && destination.Location == null, Is.True);
        var changedTile = originalMove.Path.Skip(1).FirstOrDefault(t =>
            t != destination && t.City == null && t.Location == null);
        Assert.That(changedTile, Is.Not.Null, "Need a traversed non-city field tile for the terrain mutation");
        Assert.That(changedTile.Terrain.ShortName, Is.Not.EqualTo("Water"));

        // Complete normal commands between scopes; do not mutate Army.Tile/MovesRemaining or restore private state.
        var beforeMoves = army.MovesRemaining;
        ExecuteToTerminal(new SelectArmyCommand(controllers.ArmyController, stack));
        ExecuteToTerminal(new MoveOnceCommand(controllers.ArmyController, stack, destination.X, destination.Y));
        ExecuteToTerminal(new DeselectArmyCommand(controllers.ArmyController, stack));
        Assert.That(army.Tile, Is.SameAs(destination));
        Assert.That(army.MovesRemaining, Is.LessThan(beforeMoves).And.GreaterThan(0));
        changedTile.Terrain = MapBuilder.TerrainKinds["Water"]; // Explicit fixture stimulus, outside any planning scope.
        var frozen = JsonConvert.SerializeObject(GamePersistance.SnapshotGame(Game.Current));
        var before = State();
        probe.ResetPaths();
        var second = planner.ExecuteTurnAndReturnCommands(World.Current);
        var candidateQueries = probe.PathQueries;
        Assert.That(candidateQueries, Is.GreaterThan(0));
        Assert.That(ScopeField().GetValue(capture), Is.Null);
        var candidateCommands = Commands(second);
        Assert.That(second.OfType<MoveOnceCommand>().Any(), Is.True);
        Assert.That(second.OfType<MoveOnceCommand>().All(m => m.Path[0] == destination &&
            !m.Path.Any(t => ReferenceEquals(t, changedTile))), Is.True,
            "No cached old origin or now-impassable tile may leak into the next decision");
        Assert.That(JToken.DeepEquals(before, State()), Is.True, "Planning must leave world and RNG unchanged");

        GameFactory.Load(JsonConvert.DeserializeObject<GameEntity>(frozen));
        Assert.That(JToken.DeepEquals(before, State()), Is.True, "Normal load must preserve the exact comparison state");
        var realRouter = new DijkstraPathingStrategy();
        Game.Current.PathingStrategy = new UncachedDijkstra(realRouter);
        var freshCapture = Capture();
        var referencePlanner = new AiController(new SimpleStrategicModule(), new List<ITacticalModule> { freshCapture });
        probe.ResetPaths();
        JToken reference;
        try { reference = Commands(referencePlanner.ExecuteTurnAndReturnCommands(World.Current)); }
        finally { Game.Current.PathingStrategy = realRouter; }
        Assert.That(probe.PathQueries, Is.GreaterThan(0));
        Assert.That(JToken.DeepEquals(candidateCommands, reference), Is.True,
            "Ordered command types/actors/targets/routes and flags must match fresh uncached planning");
        Assert.That(JToken.DeepEquals(before, State()), Is.True, "Reference planning must also preserve full state/RNG");
    }

    private CaptureModule Capture()
    {
        // Recreate controllers when loading a fresh state; controllers themselves hold no old army references.
        controllers = TestUtilities.CreateControllerProvider();
        return new CaptureModule(controllers.ArmyController, controllers.CityController,
            TestUtilities.CreateLogFactory().CreateLogger());
    }

    private static FieldInfo ScopeField()
    {
        var field = typeof(CaptureModule).GetField("decisionPaths", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(field, Is.Not.Null, "Requires the candidate's actual scope integration");
        return field;
    }

    private static IPathingStrategy NewWrapper()
    {
        var type = typeof(AiController).Assembly.GetType("Wism.Client.AI.Services.CaptureDecisionPaths");
        Assert.That(type, Is.Not.Null);
        return (IPathingStrategy)Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.NonPublic,
            null, new object[] { new DijkstraPathingStrategy(), null }, null);
    }

    private static void ExecuteToTerminal(Command command)
    {
        for (var attempt = 0; attempt < 64; attempt++)
        {
            var result = command.Execute();
            if (result == ActionState.InProgress) continue;
            Assert.That(result, Is.EqualTo(ActionState.Succeeded), command.GetType().Name);
            return;
        }
        Assert.Fail("Fixture command did not terminate: " + command.GetType().Name);
    }

    private static JObject State()
    {
        var value = JObject.FromObject(GamePersistance.SnapshotGame(Game.Current));
        value.Remove("Timestamp");
        return value;
    }

    private static JToken Commands(List<ICommandAction> commands)
    {
        Assert.That(commands.All(c => c is SelectArmyCommand || c is MoveOnceCommand || c is DeselectArmyCommand), Is.True);
        var persisted = CommandPersistence.SnapshotCommands(commands.Cast<Command>().ToList());
        return JToken.FromObject(commands.Select((c, i) => new { Type = c.GetType().FullName, State = persisted[i] }).ToArray());
    }

    private sealed class ThrowAfterCapture : ITacticalModule
    {
        private readonly Func<IPathingStrategy> observe;
        internal bool Enabled = true;
        internal IPathingStrategy Observed;
        internal ThrowAfterCapture(Func<IPathingStrategy> observe) { this.observe = observe; }
        public IEnumerable<IBid> GenerateBids(World world)
        {
            if (Enabled)
            {
                Observed = observe();
                throw new InvalidOperationException("injected-after-capture-bidding");
            }
            return Array.Empty<IBid>();
        }
        public IEnumerable<ICommandAction> GenerateCommands(List<Army> armies, World world) => Array.Empty<ICommandAction>();
    }

    private sealed class UncachedDijkstra : IPathingStrategy
    {
        private readonly DijkstraPathingStrategy inner;
        internal UncachedDijkstra(DijkstraPathingStrategy inner) { this.inner = inner; }
        public void FindShortestRoute(Tile[,] map, List<Army> armies, Tile target,
            out IList<Tile> route, out float distance, bool ignoreClan = false)
            => inner.FindShortestRoute(map, armies, target, out route, out distance, ignoreClan);
    }
}
