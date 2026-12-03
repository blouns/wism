using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Wism.Client.Core;
using Wism.Client.Core.Armies;
using Wism.Client.Core.Armies.MovementStrategies;
using Wism.Client.Core.Armies.TerrainTraversalStrategies;
using Wism.Client.Diagnostics;
using Wism.Client.Data;
using Wism.Client.Factories;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;
using Wism.Client.Pathing;

namespace Wism.Client.Test.Unit;

[TestFixture]
public sealed class SettledNodeTests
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
    [TestCase("naval-hero-flight", false)]
    [TestCase("naval-hero-flight", true)]
    public void ExactRoutesDistanceBitsAndExpandedWorkMatchMemoizedBaseline(string stack, bool varied)
    {
        var f = Make(stack, varied);
        var enemy = Game.Current.Players.First(p => p != f.Armies[0].Player);
        var blocker = ArmyFactory.CreateArmy(enemy, Info("Blocker", true, false, false));
        blocker.Tile = f.Map[6, 5];
        foreach (var visiting in new[] { false, true })
        {
            blocker.Tile.Armies = visiting ? null : new List<Army> { blocker };
            blocker.Tile.VisitingArmies = visiting ? new List<Army> { blocker } : null;
            foreach (var ignore in new[] { false, true })
            foreach (var target in new[] { f.Map[0, 0], f.Map[1, 1], f.Map[11, 9], f.Map[0, 9], f.Map[11, 0], blocker.Tile })
                Compare(f, target, ignore);
        }
        new DijkstraPathingStrategy().FindShortestRoute(f.Map, f.Armies, f.Map[1, 1], out var route, out _);
        Assert.That(route, Is.Not.Empty, "Fixture must exercise a real traversable route.");
    }

    [Test]
    public void EqualCostTiesAndRepeatedQueriesRetainOrderedTileIdentity()
    {
        var f = Make("foot", false);
        var candidate = new DijkstraPathingStrategy();
        var baseline = new SettledBaselineDijkstra();
        foreach (var target in new[] { f.Map[11, 9], f.Map[9, 9], f.Map[0, 9], f.Map[11, 0], f.Map[11, 9] })
            Assert.That(Observe(candidate, f, target), Is.EqualTo(Observe(baseline, f, target)));
        f.Armies[0].Info.TerrainMovementCosts["Road"] = 9;
        Compare(f, f.Map[11, 9]);
        foreach (var tile in f.Map) { tile.X = 0; tile.Y = 0; }
        // Zero diagonal bias and duplicate coordinate labels must not merge distinct graph nodes.
        Compare(f, f.Map[11, 9]);
    }

    [Test]
    public void UnreachableAndThenReachableQueryDoNotLeakSettlement()
    {
        var f = Make("foot", false);
        var candidate = new DijkstraPathingStrategy();
        Predicate<Tile> wall = tile => tile.X != 6;
        var expected = Observe(new SettledBaselineDijkstra(), f, f.Map[11, 9], false, wall);
        Assert.That(Observe(candidate, f, f.Map[11, 9], false, wall), Is.EqualTo(expected));
        candidate.FindShortestRoute(f.Map, f.Armies, f.Map[11, 9], out var none, out var cost, false, wall);
        Assert.That(none, Is.Empty);
        Assert.That(cost, Is.EqualTo((float)int.MaxValue));
        candidate.FindShortestRoute(f.Map, f.Armies, f.Map[11, 9], out var route, out _, false, null);
        Assert.That(route, Is.Not.Empty);
        Assert.That(Observe(candidate, f, f.Map[11, 9]),
            Is.EqualTo(Observe(new SettledBaselineDijkstra(), f, f.Map[11, 9])));
    }

    [TestCase("movement")]
    [TestCase("traversal")]
    [TestCase("predicate")]
    [TestCase("movement-throw")]
    [TestCase("predicate-throw")]
    [TestCase("empty")]
    public void CustomCallbackOrderMutationAndErrorsMatchLiteralBaseline(string mode)
    {
        var expected = Trace(new SettledBaselineDijkstra(), mode);
        var actual = Trace(new DijkstraPathingStrategy(), mode);
        Assert.That(actual, Is.EqualTo(expected));
        Assert.That(actual, Does.Contain("callback:"), "No empty callback control.");
        if (mode.Contains("throw"))
            Assert.That(actual, Does.Contain("error:System.InvalidOperationException:intentional route callback"));
        Assert.That(actual, Does.Contain(mode.Contains("throw") || mode == "empty" ? "error:" : "result:"));
    }

    [TestCase("null-map")]
    [TestCase("empty-armies")]
    [TestCase("thin-map")]
    [TestCase("null-member")]
    [TestCase("null-terrain")]
    [TestCase("null-coordinator")]
    public void InvalidInputsPreserveExceptionTypeAndMessage(string defect)
    {
        string Run(IConstrainedPathingStrategy strategy)
        {
            var f = Make("foot", false);
            if (defect == "null-map") f.Map = null;
            if (defect == "empty-armies") f.Armies.Clear();
            if (defect == "thin-map") f.Map = new Tile[1, 2];
            if (defect == "null-member") f.Armies[0] = null;
            if (defect == "null-terrain") f.Map[1, 0].Terrain = null;
            if (defect == "null-coordinator") Game.Current.MovementCoordinator = null;
            var rng = RandomState();
            try { strategy.FindShortestRoute(f.Map, f.Armies, new Tile { X = 11, Y = 9 }, out _, out _); }
            catch (Exception e) { return e.GetType().FullName + ":" + e.Message; }
            finally { Assert.That(RandomState(), Is.EqualTo(rng)); }
            return "NO ERROR";
        }
        var expected = Run(new SettledBaselineDijkstra());
        Assert.That(expected, Is.Not.EqualTo("NO ERROR"));
        Assert.That(Run(new DijkstraPathingStrategy()), Is.EqualTo(expected));
    }

    [Test]
    public void RepeatedRelaxationKeepsDuplicateQueueEntriesAndSettledEdgeEarlyReturn()
    {
        // Exercise the actual private queue/relaxation helper without production instrumentation.
        // This accepts the baseline visited-set signature and candidate flag signature.
        foreach (var router in new[] { typeof(SettledBaselineDijkstra), typeof(DijkstraPathingStrategy) })
        {
            var f = Make("foot", false);
            var graphType = router.GetNestedType("LazyGraph", BindingFlags.NonPublic);
            var queueType = router.GetNestedType("PathNodeQueue", BindingFlags.NonPublic);
            Assert.That(graphType, Is.Not.Null);
            Assert.That(queueType, Is.Not.Null);
            var graph = Activator.CreateInstance(graphType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null, new object[] { f.Map, f.Armies, f.Map[11, 9], false, null }, null);
            var queue = Activator.CreateInstance(queueType, true);
            var indexer = graphType.GetProperty("Item");
            var source = (PathNode)indexer.GetValue(graph, new object[] { 0, 0 });
            var neighbor = (PathNode)indexer.GetValue(graph, new object[] { 1, 0 });
            var update = router.GetMethod("UpdateNeighborIfShorter", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.That(update, Is.Not.Null);
            var visited = new HashSet<PathNode>();
            bool hasVisited = update.GetParameters().Any(p => p.ParameterType == typeof(HashSet<PathNode>));
            void Relax(PathNode to, object routeGraph)
            {
                var args = hasVisited
                    ? new object[] { queue, visited, source, to, f.Armies, routeGraph }
                    : new object[] { queue, source, to, f.Armies, routeGraph };
                update.Invoke(null, args);
            }
            source.Distance = 20;
            Relax(neighbor, graph);
            var oldDistance = neighbor.Distance;
            source.Distance = 0;
            Relax(neighbor, graph);
            Assert.That(neighbor.Distance, Is.LessThan(oldDistance));
            Assert.That(queueType.GetProperty("Count").GetValue(queue), Is.EqualTo(2));
            var dequeue = queueType.GetMethod("Dequeue");
            var first = dequeue.Invoke(queue, null);
            var second = dequeue.Invoke(queue, null);
            Assert.That(first.GetType().GetProperty("Node").GetValue(first), Is.SameAs(neighbor));
            Assert.That(second.GetType().GetProperty("Node").GetValue(second), Is.SameAs(neighbor));
            Assert.That(first.GetType().GetProperty("Distance").GetValue(first), Is.EqualTo(neighbor.Distance));
            Assert.That(second.GetType().GetProperty("Distance").GetValue(second), Is.EqualTo(oldDistance));
            Assert.That(oldDistance, Is.GreaterThan(neighbor.Distance), "Second entry satisfies the unchanged stale-distance guard.");
            if (hasVisited) visited.Add(neighbor);
            else neighbor.GetType().GetProperty("Settled").SetValue(neighbor, true);
            // Null graph deliberately throws if a settled or null edge reaches cost evaluation.
            Relax(neighbor, null);
            Relax(null, null);
            Assert.That(queueType.GetProperty("Count").GetValue(queue), Is.EqualTo(0));
        }
    }

    [Test, Explicit("Separately admitted bounded witness; no native/frame or overall AI gain claim.")]
    public void FixedBurstAgainstMemoizedBaselineReportsTimeAndAllocatedBytes()
    {
        Assert.That(PerformanceProbe.Current, Is.Null);
        const int pairs = 5, queries = 16;
        var wall = Stopwatch.StartNew();
        TestContext.Out.WriteLine($"runtime={Environment.Version}; x64={Environment.Is64BitProcess}; serverGC={System.Runtime.GCSettings.IsServerGC}; frequency={Stopwatch.Frequency}");
        foreach (var stack in new[] { "foot", "hero-flight", "naval-hero-flight" })
        {
            var f = Make(stack, false, 48, 40);
            foreach (var target in new[] { f.Map[1, 0], f.Map[47, 39] })
            {
                Compare(f, target);
                var work = Observe(new SettledBaselineDijkstra(), f, target);
                TestContext.Out.WriteLine($"parity stack={stack}; target={target.X},{target.Y}; exactRouteAndFloatBits=true; rngUnchanged=true; {work.Substring(work.IndexOf('|') + 1)}");
                var baseline = new SettledBaselineDijkstra();
                var candidate = new DijkstraPathingStrategy();
                for (int i = 0; i < 4; i++)
                {
                    baseline.FindShortestRoute(f.Map, f.Armies, target, out _, out _);
                    candidate.FindShortestRoute(f.Map, f.Armies, target, out _, out _);
                }
                var aTicks = new List<long>(); var bTicks = new List<long>();
                var aBytes = new List<long>(); var bBytes = new List<long>();
                for (int pair = 0; pair < pairs; pair++)
                {
                    if (pair % 2 == 0) { Measure(baseline, aTicks, aBytes); Measure(candidate, bTicks, bBytes); }
                    else { Measure(candidate, bTicks, bBytes); Measure(baseline, aTicks, aBytes); }
                }
                TestContext.Out.WriteLine($"stack={stack}; target={target.X},{target.Y}; pairs={pairs}; queriesPerBatch={queries}; baselineTicks=[{string.Join(",", aTicks)}]; candidateTicks=[{string.Join(",", bTicks)}]; baselineBytes=[{string.Join(",", aBytes)}]; candidateBytes=[{string.Join(",", bBytes)}]");
                Compare(f, target);

                void Measure(IPathingStrategy router, List<long> ticks, List<long> bytes)
                {
                    if (wall.Elapsed.TotalSeconds >= 30) Assert.Fail("Witness budget reached; censored, do not extend/retry for gain.");
                    var rng = RandomState();
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    long start = Stopwatch.GetTimestamp();
                    for (int i = 0; i < queries; i++) router.FindShortestRoute(f.Map, f.Armies, target, out _, out _);
                    long elapsed = Stopwatch.GetTimestamp() - start;
                    long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                    ticks.Add(elapsed); bytes.Add(allocated);
                    Assert.That(RandomState(), Is.EqualTo(rng), "Timed routing must not consume RNG.");
                    if (wall.Elapsed.TotalSeconds >= 30) Assert.Fail("Witness budget reached; preserve partial rows, no adoption credit.");
                }
            }
        }
    }

    private static string Trace(IConstrainedPathingStrategy router, string mode)
    {
        var f = Make("foot", false);
        var log = new List<string>();
        int calls = 0;
        void Callback(Tile tile)
        {
            log.Add($"callback:{++calls}:{tile.X},{tile.Y}");
            // Mutation is deterministic per callback, with fresh state for each arm.
            f.Map[5, 5].Terrain.MovementCost = calls % 7 + 1;
            f.Armies[0].Info.TerrainMovementCosts["Road"] = calls % 7 + 1;
            if (mode.Contains("throw") && calls == 9) throw new InvalidOperationException("intentional route callback");
        }
        Predicate<Tile> predicate = null;
        if (mode.StartsWith("predicate")) predicate = tile => { Callback(tile); return true; };
        else if (mode == "traversal") Game.Current.TraversalStrategy = new CallbackTraversal(Callback);
        else Game.Current.MovementCoordinator = new MovementStrategyCoordinator(
            new List<IMovementStrategy> { new CallbackMovement(Callback, mode == "empty") });
        try { log.Add("result:" + Observe(router, f, f.Map[11, 9], false, predicate)); }
        catch (Exception e) when (!(e is AssertionException))
        { log.Add("error:" + e.GetType().FullName + ":" + e.Message); }
        log.Add("final-cost:" + f.Map[5, 5].Terrain.MovementCost);
        log.Add("final-army-cost:" + f.Armies[0].Info.TerrainMovementCosts["Road"]);
        return string.Join("|", log);
    }

    private static void Compare(Fixture f, Tile target, bool ignore = false)
    {
        Assert.That(Observe(new DijkstraPathingStrategy(), f, target, ignore),
            Is.EqualTo(Observe(new SettledBaselineDijkstra(), f, target, ignore)));
    }

    private static string Observe(IConstrainedPathingStrategy router, Fixture f, Tile target,
        bool ignore = false, Predicate<Tile> predicate = null)
    {
        var prior = PerformanceProbe.Current;
        var probe = new PerformanceProbe(_ => { });
        var rng = RandomState();
        try
        {
            PerformanceProbe.Current = probe;
            router.FindShortestRoute(f.Map, f.Armies, target, out var route, out var cost, ignore, predicate);
            var indices = new Dictionary<Tile, int>();
            int i = 0; foreach (var tile in f.Map) indices.Add(tile, i++);
            return BitConverter.SingleToInt32Bits(cost) + ":" + string.Join(",", route.Select(tile => indices[tile])) +
                $"|queries:{probe.PathQueries}|expanded:{probe.ExpandedNodes}|cells:{probe.GraphCells}";
        }
        finally
        {
            PerformanceProbe.Current = prior;
            Assert.That(RandomState(), Is.EqualTo(rng), "Routes and error paths must preserve RNG state.");
        }
    }

    private static string RandomState()
    {
        Assert.That(Game.Current.Random, Is.TypeOf<DeterministicRandom>());
        var random = (DeterministicRandom)Game.Current.Random;
        return Game.Current.RandomSeed + ":" + random.Inext + ":" + random.Inextp + ":" +
            string.Join(",", random.ExportSeedArray());
    }

    private static Fixture Make(string stack, bool varied, int width = 12, int height = 10)
    {
        Game.CreateDefaultGame();
        var map = new Tile[width, height];
        var names = new[] { "Road", "Grass", "Forest", "Hill", "Mountain", "Water", "Bridge" };
        var random = new Random(73119);
        for (int x = 0; x < width; x++) for (int y = 0; y < height; y++)
            map[x, y] = new Tile { X = x, Y = y, Terrain = Terrain.Create(ModFactory.FindTerrainInfo(
                varied ? names[random.Next(names.Length)] : stack.Contains("naval") ? "Water" : "Road")) };
        map[0, 0].Terrain = Terrain.Create(ModFactory.FindTerrainInfo("Bridge"));
        map[1, 1].Terrain = Terrain.Create(ModFactory.FindTerrainInfo("Bridge"));
        World.CreateWorld(map);
        var armies = new List<Army> { Add(map[0, 0], Info(stack.Contains("hero") ? "Hero" : "Foot", true, false, false)) };
        if (stack.Contains("flight")) armies.Add(Add(map[0, 0], Info("Flyer", false, false, true)));
        if (stack.Contains("naval")) armies.Add(Add(map[0, 0], Info("Boat", false, true, false)));
        return new Fixture { Map = map, Armies = armies };
    }

    private static ArmyInfo Info(string name, bool walk, bool floats, bool fly) => new ArmyInfo
    {
        ShortName = name, DisplayName = name, CanWalk = walk, CanFloat = floats, CanFly = fly,
        Moves = 20, Strength = 3,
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
    private sealed class CallbackMovement : IMovementStrategy
    {
        private readonly Action<Tile> callback;
        private readonly bool empty;
        public CallbackMovement(Action<Tile> callback, bool empty) { this.callback = callback; this.empty = empty; }
        public bool IsRelevant(List<Army> armies, Tile tile) { callback(tile); return true; }
        public List<Army> GetArmiesWithApplicableMoves(List<Army> armies) => empty ? new List<Army>() : armies;
    }
    private sealed class CallbackTraversal : ITraversalStrategy
    {
        private readonly Action<Tile> callback;
        private readonly ITraversalStrategy inner = CompositeTraversalStrategy.CreateDefault();
        public CallbackTraversal(Action<Tile> callback) { this.callback = callback; }
        public bool CanTraverse(List<Army> armies, Tile tile, bool ignoreClan = false)
        { callback(tile); return inner.CanTraverse(armies, tile, ignoreClan); }
        public bool CanTraverse(Clan clan, ArmyInfo info, Tile tile, bool ignoreClan = false)
        { callback(tile); return inner.CanTraverse(clan, info, tile, ignoreClan); }
    }
}
