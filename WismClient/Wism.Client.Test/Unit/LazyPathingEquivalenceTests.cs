using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Pathing;

namespace Wism.Client.Test.Unit;

[TestFixture]
public sealed class LazyPathingEquivalenceTests
{
    [SetUp]
    public void Setup()
    {
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        Game.CreateDefaultGame();
    }

    [TestCase("LightInfantry", false)]
    [TestCase("LightInfantry", true)]
    [TestCase("Pegasus", false)]
    [TestCase("Pegasus", true)]
    [TestCase("Navy", false)]
    [TestCase("Navy", true)]
    public void ExactRoutesMatchEagerReferenceAcrossEdgesTerrainAndOccupancy(string kind, bool ignoreClan)
    {
        var random = new Random(1990);
        var terrain = new[] { "Grass", "Road", "Forest", "Hill", "Mountain", "Water" };
        var map = new Tile[12, 11];
        for (int x = 0; x < 12; x++)
            for (int y = 0; y < 11; y++)
                map[x, y] = new Tile { X = x, Y = y, Terrain = Terrain.Create(ModFactory.FindTerrainInfo(terrain[random.Next(terrain.Length)])) };
        World.CreateWorld(map);
        var player = Game.Current.GetCurrentPlayer();
        var enemy = Game.Current.Players.First(value => value != player);
        foreach (var point in new[] { (0, 0), (11, 0), (0, 10), (11, 10), (6, 5), (0, 5), (6, 0) })
        {
            var source = map[point.Item1, point.Item2];
            source.Terrain = Terrain.Create(ModFactory.FindTerrainInfo(kind == "Navy" ? "Water" : "Grass"));
            var mover = player.ConscriptArmy(ModFactory.FindArmyInfo(kind), source);
            var armies = new List<Army> { mover };
            Assert.That(mover.Tile, Is.SameAs(source));
            var occupied = map[5, 5];
            occupied.Terrain = Terrain.Create(ModFactory.FindTerrainInfo("Grass"));
            var blocker = enemy.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), occupied);
            foreach (var target in new[] { source, map[0, 0], map[11, 10], map[0, 10], map[11, 0], occupied, map[6, 6] })
            {
                Compare(map, armies, target, ignoreClan);
                occupied.Armies.Remove(blocker);
                occupied.VisitingArmies = new List<Army> { blocker };
                Compare(map, armies, target, ignoreClan);
                occupied.VisitingArmies.Clear();
                occupied.Armies = new List<Army> { blocker };
            }
            blocker.Kill();
            mover.Kill();
        }
    }

    [Test]
    public void ArrayAdjacencyDoesNotRequireTileCoordinatesToBeAffixed()
    {
        var map = new Tile[2, 3];
        for (int x = 0; x < 2; x++)
            for (int y = 0; y < 3; y++)
                map[x, y] = new Tile { Terrain = Terrain.Create(ModFactory.FindTerrainInfo("Grass")) };
        World.CreateWorld(map);
        var armies = new List<Army> { Game.Current.GetCurrentPlayer().ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), map[0, 0]) };
        Compare(map, armies, map[1, 2], false);
    }

    [Test]
    public void MixedHeroAndFlyingStackMatchesAcrossTerrain()
    {
        string[,] matrix = { { "S", "0", "0" }, { "0", "5", "0" }, { "0", "0", "T" } };
        var map = PathingStrategyTests.ConvertMatrixToMap(matrix, out var armies, out var target);
        var flyer = armies[0].Player.ConscriptArmy(ModFactory.FindArmyInfo("Pegasus"), armies[0].Tile);
        armies.Add(flyer);
        Compare(map, armies, target, false);
        armies.Remove(flyer);
        Compare(map, armies, target, false);
    }

    [Test]
    public void NearbyRouteAvoidsFullWorldGraphAllocation()
    {
        var map = new Tile[109, 156];
        var grass = Terrain.Create(ModFactory.FindTerrainInfo("Grass"));
        for (int x = 0; x < 109; x++)
            for (int y = 0; y < 156; y++) map[x, y] = new Tile { X = x, Y = y, Terrain = grass };
        World.CreateWorld(map);
        var armies = new List<Army> { Game.Current.GetCurrentPlayer().ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), map[50, 50]) };
        var target = map[51, 50];
        Compare(map, armies, target, false);
        long before = GC.GetAllocatedBytesForCurrentThread();
        new EagerDijkstraReference().FindShortestRoute(map, armies, target, out _, out _);
        long eager = GC.GetAllocatedBytesForCurrentThread() - before;
        before = GC.GetAllocatedBytesForCurrentThread();
        new DijkstraPathingStrategy().FindShortestRoute(map, armies, target, out _, out _);
        long lazy = GC.GetAllocatedBytesForCurrentThread() - before;
        TestContext.Out.WriteLine($"Eager allocated={eager}; lazy allocated={lazy}");
        Assert.That(lazy, Is.LessThan(eager / 2), "A nearby route must not allocate a complete world graph.");
    }

    [Test]
    public void LongOpenRouteMatchesCurrentReferenceWithLessSearchAllocation()
    {
        var map = new Tile[60, 60];
        var grass = Terrain.Create(ModFactory.FindTerrainInfo("Grass"));
        for (int x = 0; x < 60; x++)
            for (int y = 0; y < 60; y++) map[x, y] = new Tile { X = x, Y = y, Terrain = grass };
        World.CreateWorld(map);
        var armies = new List<Army> { Game.Current.GetCurrentPlayer().ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), map[3, 4]) };
        var target = map[56, 41];

        // Open grass maximizes equal-cost ties, so this also guards tie-break parity.
        new CurrentDijkstraReference().FindShortestRoute(map, armies, target, out var expected, out var expectedCost);
        new DijkstraPathingStrategy().FindShortestRoute(map, armies, target, out var actual, out var actualCost);
        Assert.That(actualCost, Is.EqualTo(expectedCost));
        Assert.That(actual, Is.EqualTo(expected));

        long before = GC.GetAllocatedBytesForCurrentThread();
        new CurrentDijkstraReference().FindShortestRoute(map, armies, target, out _, out _);
        long reference = GC.GetAllocatedBytesForCurrentThread() - before;
        before = GC.GetAllocatedBytesForCurrentThread();
        new DijkstraPathingStrategy().FindShortestRoute(map, armies, target, out _, out _);
        long production = GC.GetAllocatedBytesForCurrentThread() - before;
        TestContext.Out.WriteLine($"Reference allocated={reference}; production allocated={production}");
        // Static estimate ~0.4-0.6 once per-node neighbor lists are gone; baseline is ~1.0.
        Assert.That(production, Is.LessThan(reference * 3 / 4),
            "Per-node neighbor lists must not be allocated per expanded node.");
    }

    [TestCase("LightInfantry", false)]
    [TestCase("LightInfantry", true)]
    [TestCase("Pegasus", true)]
    [TestCase("Navy", false)]
    public void SourceTreeMatchesIndependentSearchForEveryTargetInAnyOrder(string kind, bool ignoreClan)
    {
        var random = new Random(2026);
        var terrain = new[] { "Grass", "Road", "Forest", "Hill", "Mountain", "Water" };
        var map = new Tile[14, 12];
        for (int x = 0; x < 14; x++)
            for (int y = 0; y < 12; y++)
                map[x, y] = new Tile { X = x, Y = y, Terrain = Terrain.Create(ModFactory.FindTerrainInfo(terrain[random.Next(terrain.Length)])) };
        World.CreateWorld(map);
        var player = Game.Current.GetCurrentPlayer();
        var enemy = Game.Current.Players.First(value => value != player);
        var source = map[6, 5];
        source.Terrain = Terrain.Create(ModFactory.FindTerrainInfo(kind == "Navy" ? "Water" : "Grass"));
        var armies = new List<Army> { player.ConscriptArmy(ModFactory.FindArmyInfo(kind), source) };
        foreach (var point in new[] { (4, 4), (9, 7), (0, 11) })
        {
            map[point.Item1, point.Item2].Terrain = Terrain.Create(ModFactory.FindTerrainInfo("Grass"));
            enemy.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), map[point.Item1, point.Item2]);
        }

        var targets = map.Cast<Tile>().OrderBy(_ => random.Next()).ToList();
        targets.Insert(0, targets[targets.Count - 1]);  // repeat: a settled target must answer identically
        var findRoute = CreateContinuingSearch(map, armies, ignoreClan);
        var answered = 0;
        foreach (var target in targets)
        {
            new DijkstraPathingStrategy().FindShortestRoute(map, armies, target, out var expected, out var expectedCost, ignoreClan);
            if (!findRoute(target, out var actual, out var actualCost))
            {
                // Only ignore-clan targets that the independent search would admit specially may decline.
                Assert.That(ignoreClan && !target.CanTraverseHere(armies, true), Is.True, $"Declined {target.X},{target.Y}");
                continue;
            }

            answered++;
            Assert.That(actualCost, Is.EqualTo(expectedCost), $"Cost to {target.X},{target.Y}");
            Assert.That(actual, Is.EqualTo(expected), $"Exact route to {target.X},{target.Y}");
        }

        Assert.That(answered, Is.GreaterThan(targets.Count / 3));
    }

    [Test]
    public void SourceTreeExpandsFewerNodesThanIndependentSearchesForSeveralTargets()
    {
        var map = new Tile[60, 60];
        var grass = Terrain.Create(ModFactory.FindTerrainInfo("Grass"));
        for (int x = 0; x < 60; x++)
            for (int y = 0; y < 60; y++) map[x, y] = new Tile { X = x, Y = y, Terrain = grass };
        World.CreateWorld(map);
        var armies = new List<Army> { Game.Current.GetCurrentPlayer().ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), map[30, 30]) };
        var targets = new[] { map[50, 40], map[10, 12], map[45, 5], map[31, 58], map[2, 33] };

        var independent = new Wism.Client.Diagnostics.PerformanceProbe(_ => { });
        var shared = new Wism.Client.Diagnostics.PerformanceProbe(_ => { });
        var previous = Wism.Client.Diagnostics.PerformanceProbe.Current;
        try
        {
            Wism.Client.Diagnostics.PerformanceProbe.Current = independent;
            foreach (var target in targets)
                new DijkstraPathingStrategy().FindShortestRoute(map, armies, target, out _, out _, true);
            Wism.Client.Diagnostics.PerformanceProbe.Current = shared;
            var findRoute = CreateContinuingSearch(map, armies, true);
            foreach (var target in targets)
                Assert.That(findRoute(target, out _, out _), Is.True);
        }
        finally
        {
            Wism.Client.Diagnostics.PerformanceProbe.Current = previous;
        }

        TestContext.Out.WriteLine($"Independent expansions={independent.ExpandedNodes}; shared expansions={shared.ExpandedNodes}");
        Assert.That(shared.PathQueries, Is.EqualTo(independent.PathQueries));
        Assert.That(shared.GraphCells, Is.EqualTo(independent.GraphCells), "GraphCells is declared query area, not allocation");
        // The shared search pops each node at most once; independent searches re-pop the inner disc per target.
        Assert.That(shared.ExpandedNodes, Is.LessThan(independent.ExpandedNodes / 2));
    }

    private delegate bool FindContinuingRoute(Tile target, out IList<Tile> route, out float cost);

    private static FindContinuingRoute CreateContinuingSearch(Tile[,] map, List<Army> armies, bool ignoreClan)
    {
        var strategy = new DijkstraPathingStrategy();
        var factory = typeof(DijkstraPathingStrategy).GetMethod("CreateSourceTree");
        if (factory == null)
        {
            return (Tile target, out IList<Tile> route, out float cost) =>
            {
                strategy.FindShortestRoute(map, armies, target, out route, out cost, ignoreClan);
                return true;
            };
        }

        var tree = factory.Invoke(strategy, new object[] { map, new List<Army>(armies), ignoreClan });
        Assert.That(tree, Is.Not.Null);
        return (FindContinuingRoute)Delegate.CreateDelegate(typeof(FindContinuingRoute), tree, "TryFindRoute");
    }

    private static void Compare(Tile[,] map, List<Army> armies, Tile target, bool ignoreClan)
    {
        new EagerDijkstraReference().FindShortestRoute(map, armies, target, out var expected, out var expectedCost, ignoreClan);
        new DijkstraPathingStrategy().FindShortestRoute(map, armies, target, out var actual, out var actualCost, ignoreClan);
        Assert.That(actualCost, Is.EqualTo(expectedCost));
        Assert.That(actual, Is.EqualTo(expected), $"Exact route from {armies[0].X},{armies[0].Y} to {target.X},{target.Y}");
    }
}
