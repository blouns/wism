using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NUnit.Framework;
using Wism.Client.Core;
using Wism.Client.Core.Armies;
using Wism.Client.Core.Armies.MovementStrategies;
using Wism.Client.Core.Armies.TerrainTraversalStrategies;
using Wism.Client.Factories;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;
using Wism.Client.Pathing;

namespace Wism.Client.Test.Unit;

[TestFixture]
public sealed class DestinationMovementCostTests
{
    [SetUp]
    public void Setup()
    {
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        Game.CreateDefaultGame();
    }

    [TestCase("foot", false)]
    [TestCase("foot", true)]
    [TestCase("hero-flight", false)]
    [TestCase("hero-flight", true)]
    [TestCase("naval", false)]
    [TestCase("naval", true)]
    [TestCase("mixed-ground-flight", false)]
    [TestCase("mixed-ground-flight", true)]
    [TestCase("naval-hero-flight", false)]
    [TestCase("naval-hero-flight", true)]
    public void OrderedRoutesAndFloatBitsMatchCurrentAndEager(string stack, bool ignoreClan)
    {
        var f = MakeFixture(stack, true);
        new CurrentDijkstraReference().FindShortestRoute(f.Map, f.Armies, f.Map[1, 1], out var control, out _);
        Assert.That(control, Is.Not.Empty, "Every stack must exercise a real route, not only no-path parity.");
        var enemy = Game.Current.Players.First(p => p != f.Armies[0].Player);
        var blocker = ArmyFactory.CreateArmy(enemy, Info("Blocker", true, false, false));
        blocker.Tile = f.Map[6, 5];
        blocker.Tile.Armies = new List<Army> { blocker };
        foreach (var target in new[] { f.Map[0, 0], f.Map[11, 9], f.Map[0, 9], f.Map[11, 0], f.Map[6, 5], f.Map[1, 1] })
        {
            CompareAll(f, target, ignoreClan);
            blocker.Tile.Armies = null;
            blocker.Tile.VisitingArmies = new List<Army> { blocker };
            CompareAll(f, target, ignoreClan);
            blocker.Tile.VisitingArmies = null;
            blocker.Tile.Armies = new List<Army> { blocker };
        }
    }

    [Test]
    public void QueriesObserveChangedTerrainArmyCostsCompositionAndCoordinator()
    {
        var f = MakeFixture("foot", false);
        var target = f.Map[11, 9];
        var original = Route(new DijkstraPathingStrategy(), f, target);
        CompareAll(f, target);
        f.Armies[0].Info.TerrainMovementCosts["Road"] = 9;
        CompareAll(f, target);
        Assert.That(Route(new DijkstraPathingStrategy(), f, target), Is.Not.EqualTo(original));
        f.Armies[0].Info.TerrainMovementCosts.Clear();
        foreach (var tile in f.Map) tile.Terrain.MovementCost = 5;
        CompareAll(f, target);
        f.Armies.Add(Add(f.Map[0, 0], Info("Second", true, false, false)));
        f.Armies[1].Info.TerrainMovementCosts["Road"] = 11;
        CompareAll(f, target);
        Game.Current.MovementCoordinator = new MovementStrategyCoordinator(new List<IMovementStrategy> { new StandardMovementStrategy() });
        CompareAll(f, target);
        f.Armies.RemoveAt(1);
        f.Armies[0].Info.CanFly = true;
        Game.Current.MovementCoordinator = MovementStrategyCoordinator.CreateDefault();
        CompareAll(f, target);
        Assert.That(Route(new DijkstraPathingStrategy(), f, target), Is.Not.EqualTo(original));
    }

    [TestCase("movement")]
    [TestCase("empty")]
    [TestCase("throw")]
    [TestCase("derived-strategy")]
    [TestCase("derived-coordinator")]
    [TestCase("reordered")]
    [TestCase("traversal")]
    [TestCase("predicate")]
    [TestCase("predicate-throw")]
    [TestCase("army")]
    [TestCase("resident")]
    public void CustomAndPredicateCallbacksKeepCurrentCallsMutationsAndErrors(string mode)
    {
        var expected = Record(new CurrentDijkstraReference(), mode);
        var actual = Record(new DijkstraPathingStrategy(), mode);
        Assert.That(actual, Is.EqualTo(expected), "Ordered callback trace, result/error and final costs must agree.");
        if (mode == "reordered") Assert.That(actual, Does.Not.Contain("callback:"), "The first standard strategy must still win.");
        else Assert.That(actual, Does.Contain("callback:"), "The extension must actually be exercised.");
        if (mode == "throw" || mode == "predicate-throw" || mode == "empty")
            Assert.That(actual, Does.Contain("error:"));
        else
            Assert.That(actual, Does.Contain("route:"));
    }

    [TestCase("null-map")]
    [TestCase("empty-armies")]
    [TestCase("thin-map")]
    [TestCase("null-member")]
    [TestCase("null-terrain")]
    [TestCase("null-coordinator")]
    [TestCase("null-strategy")]
    [TestCase("no-strategies")]
    public void ExceptionTypeAndMessageMatchCurrent(string defect)
    {
        string Observe(IConstrainedPathingStrategy strategy)
        {
            var f = MakeFixture("foot", false);
            var map = f.Map;
            var armies = f.Armies;
            if (defect == "null-map") map = null;
            if (defect == "empty-armies") armies = new List<Army>();
            if (defect == "thin-map") map = new Tile[1, 2];
            if (defect == "null-member") armies = new List<Army> { null };
            if (defect == "null-terrain") f.Map[1, 0].Terrain = null;
            if (defect == "null-coordinator") Game.Current.MovementCoordinator = null;
            if (defect == "null-strategy") Game.Current.MovementCoordinator.Strategies[0] = null;
            if (defect == "no-strategies") Game.Current.MovementCoordinator.Strategies.Clear();
            try { strategy.FindShortestRoute(map, armies, f.Map[11, 9], out _, out _); }
            catch (Exception e) { return e.GetType().FullName + ":" + e.Message; }
            return "NO ERROR";
        }
        var expected = Observe(new CurrentDijkstraReference());
        Assert.That(expected, Is.Not.EqualTo("NO ERROR"));
        Assert.That(Observe(new DijkstraPathingStrategy()), Is.EqualTo(expected));
    }

    [Test]
    public void SourceIsTargetDoesNotEagerlyAskMissingCoordinatorForCost()
    {
        var f = MakeFixture("foot", false);
        Game.Current.MovementCoordinator = null;
        CompareAll(f, f.Map[0, 0]);
    }

    [Test]
    public void OutOfBoundsSourceKeepsEarlyReturnEvenWithoutGame()
    {
        var f = MakeFixture("foot", false);
        var previous = Game.Current;
        f.Armies[0].Tile = new Tile { X = -1, Y = 0 };
        try
        {
            Game.RestoreCurrent(null);
            var expected = Route(new CurrentDijkstraReference(), f, f.Map[11, 9]);
            Assert.That(Route(new DijkstraPathingStrategy(), f, f.Map[11, 9]), Is.EqualTo(expected));
        }
        finally { Game.RestoreCurrent(previous); }
    }

    [Test]
    public void UnaffixedCoordinatesKeepCurrentAndEagerArithmetic()
    {
        var f = MakeFixture("foot", false);
        foreach (var tile in f.Map) { tile.X = 0; tile.Y = 0; }
        CompareAll(f, f.Map[11, 9]);
    }

    [Test, Explicit("Bounded micro witness; requires separate runtime admission. Not a native performance claim.")]
    public void FixedBurstReportsAllocationAndTimingForAdoption()
    {
        Assert.That(Wism.Client.Diagnostics.PerformanceProbe.Current, Is.Null, "Measure without an active recorder.");
        TestContext.Out.WriteLine($"runtime={Environment.Version}; x64={Environment.Is64BitProcess}; serverGC={System.Runtime.GCSettings.IsServerGC}");
        foreach (var stack in new[] { "foot", "hero-flight", "naval-hero-flight" })
        {
            var f = MakeFixture(stack, false);
            var targets = new[] { f.Map[1, 0], f.Map[11, 9] };
            foreach (var target in targets)
            {
                CompareAll(f, target);
                var current = new CurrentDijkstraReference();
                var candidate = new DijkstraPathingStrategy();
                for (int i = 0; i < 4; i++) { Route(current, f, target); Route(candidate, f, target); }
                var aBytes = new List<long>(); var bBytes = new List<long>();
                var aTicks = new List<long>(); var bTicks = new List<long>();
                var wall = Stopwatch.StartNew();
                for (int pair = 0; pair < 5; pair++)
                {
                    if (wall.Elapsed > TimeSpan.FromSeconds(10)) Assert.Fail("Witness wall budget reached; do not extend/retry to pass.");
                    if (pair % 2 == 0) { Measure(current, aBytes, aTicks); Measure(candidate, bBytes, bTicks); }
                    else { Measure(candidate, bBytes, bTicks); Measure(current, aBytes, aTicks); }
                }
                TestContext.Out.WriteLine($"stack={stack}; target={target.X},{target.Y}; pairs=5; queriesPerBatch=16; frequency={Stopwatch.Frequency}; currentBytes=[{string.Join(",", aBytes)}]; candidateBytes=[{string.Join(",", bBytes)}]; currentTicks=[{string.Join(",", aTicks)}]; candidateTicks=[{string.Join(",", bTicks)}]");
                // Timing is evidence, not a flaky pass/fail threshold. Long routes must actually save allocation.
                if (target.X == 11) Assert.That(bBytes.Sum(), Is.LessThan(aBytes.Sum()));

                void Measure(IPathingStrategy strategy, List<long> bytes, List<long> ticks)
                {
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    long start = Stopwatch.GetTimestamp();
                    for (int i = 0; i < 16; i++) strategy.FindShortestRoute(f.Map, f.Armies, target, out _, out _);
                    long elapsed = Stopwatch.GetTimestamp() - start;
                    long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                    bytes.Add(allocated); ticks.Add(elapsed);
                }
            }
        }
    }

    private static string Record(IConstrainedPathingStrategy strategy, string mode)
    {
        var f = MakeFixture("foot", false);
        var log = new List<string>();
        int calls = 0;
        void Callback(Tile tile)
        {
            log.Add($"callback:{++calls}:{tile.X},{tile.Y}");
            f.Map[5, 5].Terrain.MovementCost = calls % 7 + 1;
            if ((mode == "throw" || mode == "predicate-throw") && calls == 9)
                throw new InvalidOperationException("deliberate callback failure");
        }
        Predicate<Tile> predicate = null;
        if (mode == "predicate" || mode == "predicate-throw") predicate = tile => { Callback(tile); return true; };
        else if (mode == "traversal") Game.Current.TraversalStrategy = new CallbackTraversal(Callback);
        else if (mode == "army")
        {
            var old = f.Armies[0];
            var replacement = new CallbackArmy { Info = old.Info, Player = old.Player, Tile = old.Tile, OnRead = () => Callback(old.Tile) };
            f.Armies[0] = replacement;
            old.Tile.Armies = new List<Army> { replacement };
        }
        else if (mode == "resident")
        {
            // Default naval traversal reads the resident's virtual CanFloat before admitting water.
            var tile = f.Map[5, 5];
            tile.Terrain = Terrain.Create(ModFactory.FindTerrainInfo("Water"));
            tile.Armies = new List<Army> { new CallbackArmy { Info = Info("Resident", false, true, false), Player = f.Armies[0].Player, Tile = tile, OnRead = () => Callback(tile) } };
        }
        else
        {
            IMovementStrategy callback = mode == "derived-strategy"
                ? new DerivedMovement(Callback) : new CallbackMovement(Callback, mode == "empty");
            var list = new List<IMovementStrategy> { callback };
            if (mode == "reordered") list = new List<IMovementStrategy> { new StandardMovementStrategy(), callback };
            Game.Current.MovementCoordinator = mode == "derived-coordinator"
                ? new DerivedCoordinator(list) : new MovementStrategyCoordinator(list);
        }
        try
        {
            strategy.FindShortestRoute(f.Map, f.Armies, f.Map[11, 9], out var route, out var cost, false, predicate);
            log.Add("route:" + Signature(route, cost));
        }
        catch (Exception e) { log.Add("error:" + e.GetType().FullName + ":" + e.Message); }
        log.Add("finalCost:" + f.Map[5, 5].Terrain.MovementCost);
        return string.Join("|", log);
    }

    private static void CompareAll(Fixture f, Tile target, bool ignoreClan = false)
    {
        var expected = Route(new CurrentDijkstraReference(), f, target, ignoreClan);
        Assert.That(Route(new EagerDijkstraReference(), f, target, ignoreClan), Is.EqualTo(expected));
        Assert.That(Route(new DijkstraPathingStrategy(), f, target, ignoreClan), Is.EqualTo(expected));
    }

    private static string Route(IPathingStrategy strategy, Fixture f, Tile target, bool ignoreClan = false)
    {
        strategy.FindShortestRoute(f.Map, f.Armies, target, out var route, out var cost, ignoreClan);
        // Array identity matters too when coordinates are intentionally unaffixed.
        var indices = new Dictionary<Tile, int>();
        int index = 0; foreach (var tile in f.Map) indices.Add(tile, index++);
        return BitConverter.SingleToInt32Bits(cost) + ":" + string.Join(",", route.Select(tile => indices[tile]));
    }

    private static string Signature(IList<Tile> route, float cost) => BitConverter.SingleToInt32Bits(cost) + ":" + string.Join(";", route.Select(t => $"{t.X},{t.Y}"));

    private static Fixture MakeFixture(string stack, bool varied)
    {
        Game.CreateDefaultGame();
        var map = new Tile[12, 10];
        var names = new[] { "Road", "Grass", "Forest", "Hill", "Mountain", "Water", "Bridge" };
        var random = new Random(73119);
        for (int x = 0; x < 12; x++) for (int y = 0; y < 10; y++)
            map[x, y] = new Tile { X = x, Y = y, Terrain = Terrain.Create(ModFactory.FindTerrainInfo(varied ? names[random.Next(names.Length)] : stack.Contains("naval") ? "Water" : "Road")) };
        map[0, 0].Terrain = Terrain.Create(ModFactory.FindTerrainInfo("Bridge"));
        map[1, 1].Terrain = Terrain.Create(ModFactory.FindTerrainInfo("Bridge"));
        World.CreateWorld(map);
        var armies = new List<Army>();
        if (stack.Contains("hero")) armies.Add(Add(map[0, 0], Info("Hero", true, false, false)));
        else armies.Add(Add(map[0, 0], Info("Foot", true, false, false)));
        if (stack.Contains("flight")) armies.Add(Add(map[0, 0], Info("Flyer", false, false, true)));
        if (stack.Contains("naval")) armies.Add(Add(map[0, 0], Info("Boat", false, true, false)));
        return new Fixture { Map = map, Armies = armies };
    }

    private static ArmyInfo Info(string name, bool walk, bool floats, bool fly) => new ArmyInfo
    {
        ShortName = name, DisplayName = name, CanWalk = walk, CanFloat = floats, CanFly = fly, Moves = 20, Strength = 3,
        TerrainMovementCosts = new Dictionary<string, int> { ["Road"] = 2, ["Forest"] = 6, ["Hill"] = 3, ["Water"] = 4, ["Bridge"] = 2 }
    };

    private static Army Add(Tile tile, ArmyInfo info)
    {
        var player = Game.Current.GetCurrentPlayer();
        var army = ArmyFactory.CreateArmy(player, info);
        army.Tile = tile;
        if (tile.Armies == null) tile.Armies = new List<Army>();
        tile.Armies.Add(army);
        player.AddArmy(army);
        return army;
    }

    private sealed class Fixture { public Tile[,] Map; public List<Army> Armies; }
    private sealed class DerivedCoordinator : MovementStrategyCoordinator { public DerivedCoordinator(List<IMovementStrategy> list) : base(list) { } }
    private class CallbackMovement : IMovementStrategy
    {
        private readonly Action<Tile> callback;
        private readonly bool empty;
        public CallbackMovement(Action<Tile> callback, bool empty) { this.callback = callback; this.empty = empty; }
        public bool IsRelevant(List<Army> armies, Tile tile) { callback(tile); return true; }
        public List<Army> GetArmiesWithApplicableMoves(List<Army> armies) => empty ? new List<Army>() : armies;
    }
    private sealed class DerivedMovement : StandardMovementStrategy, IMovementStrategy
    {
        private readonly Action<Tile> callback;
        public DerivedMovement(Action<Tile> callback) { this.callback = callback; }
        bool IMovementStrategy.IsRelevant(List<Army> armies, Tile tile) { callback(tile); return true; }
        List<Army> IMovementStrategy.GetArmiesWithApplicableMoves(List<Army> armies) => armies;
    }
    private sealed class CallbackTraversal : ITraversalStrategy
    {
        private readonly Action<Tile> callback;
        private readonly ITraversalStrategy inner = CompositeTraversalStrategy.CreateDefault();
        public CallbackTraversal(Action<Tile> callback) { this.callback = callback; }
        public bool CanTraverse(List<Army> armies, Tile tile, bool ignoreClan = false) { callback(tile); return inner.CanTraverse(armies, tile, ignoreClan); }
        public bool CanTraverse(Clan clan, ArmyInfo info, Tile tile, bool ignoreClan = false) { callback(tile); return inner.CanTraverse(clan, info, tile, ignoreClan); }
    }
    private sealed class CallbackArmy : Army
    {
        public Action OnRead;
        public override bool CanFly { get { OnRead(); return base.CanFly; } }
        public override bool CanFloat { get { OnRead(); return base.CanFloat; } }
    }
}
