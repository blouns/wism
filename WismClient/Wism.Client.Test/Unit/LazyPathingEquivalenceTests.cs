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

    [TestCase("LightInfantry", 3)]
    [TestCase("LightInfantry", 6)]
    [TestCase("Pegasus", 4)]
    [TestCase("Navy", 5)]
    [TestCase("Mounted", 6)]
    public void ConstrainedSourceTreeAndCostNeutralAdmissionMatchIndependentConstrainedSearch(string kind, int budget)
    {
        // Mirrors GarrisonPolicy's approach admission: a room check plus a box around the mover.
        var wrap = Type.GetType("Wism.Client.Pathing.CostNeutralTileAdmission, Wism.Client.Core")?.GetMethod("Wrap");
        var factory = typeof(DijkstraPathingStrategy).GetMethod("CreateSourceTree",
            new[] { typeof(Tile[,]), typeof(List<Army>), typeof(bool), typeof(Predicate<Tile>) });
        Assert.That(wrap, Is.Not.Null, "Cost-neutral admission is required");
        Assert.That(factory, Is.Not.Null, "Constrained source trees are required");

        var random = new Random(4242 + budget);
        var terrain = new[] { "Grass", "Road", "Forest", "Hill", "Mountain", "Water" };
        var map = new Tile[15, 13];
        for (int x = 0; x < 15; x++)
            for (int y = 0; y < 13; y++)
                map[x, y] = new Tile { X = x, Y = y, Terrain = Terrain.Create(ModFactory.FindTerrainInfo(terrain[random.Next(terrain.Length)])) };
        World.CreateWorld(map);
        var player = Game.Current.GetCurrentPlayer();
        var enemy = Game.Current.Players.First(value => value != player);
        var source = map[7, 6];
        source.Terrain = Terrain.Create(ModFactory.FindTerrainInfo(kind == "Navy" ? "Water" : "Grass"));
        if (kind == "Navy")
        {
            // A ragged lake gives the ship several water targets with mixed coastal neighbours.
            for (int x = 3; x <= 11; x++)
                for (int y = 3; y <= 9; y++)
                    if (random.Next(4) != 0)
                        map[x, y].Terrain = Terrain.Create(ModFactory.FindTerrainInfo("Water"));
        }

        var mover = player.ConscriptArmy(ModFactory.FindArmyInfo(kind == "Mounted" ? "Pegasus" : kind), source);
        var armies = new List<Army> { mover };
        if (kind == "Mounted")
        {
            // A hero riding a flyer pays 1 on city tiles and 2 on other grass: same terrain, different cost.
            armies.Add(player.HireHero(source));
            foreach (var corner in new[] { map[3, 2], map[10, 9] })
            {
                var city = City.Create(new Wism.Client.Modules.Infos.CityInfo
                {
                    ShortName = "Mounted" + corner.X, DisplayName = "Mounted" + corner.X, Income = 20,
                    ProductionInfos = Array.Empty<Wism.Client.Modules.Infos.ProductionInfo>()
                });
                World.Current.AddCity(city, corner);
                player.ClaimCity(city);
                foreach (var cell in city.GetTiles())
                    cell.Terrain = Terrain.Create(ModFactory.FindTerrainInfo("Grass"));
            }
        }

        foreach (var point in new[] { (5, 5), (9, 7), (8, 4), (6, 8) })
        {
            map[point.Item1, point.Item2].Terrain = Terrain.Create(ModFactory.FindTerrainInfo("Grass"));
            enemy.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), map[point.Item1, point.Item2]);
        }

        // A full friendly tile fails HasRoom; a dead resident must be pruned identically by every search.
        var full = map[8, 6];
        full.Terrain = Terrain.Create(ModFactory.FindTerrainInfo("Grass"));
        for (var i = 0; i < 8; i++) player.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), full);
        var dead = map[6, 6];
        dead.Terrain = Terrain.Create(ModFactory.FindTerrainInfo("Grass"));
        player.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), dead).Kill();

        Predicate<Tile> admit = tile => tile == mover.Tile || (tile.HasRoom(1) &&
            Math.Abs(tile.X - mover.Tile.X) <= budget && Math.Abs(tile.Y - mover.Tile.Y) <= budget);
        var neutral = (Predicate<Tile>)wrap.Invoke(null, new object[] { admit });
        var strategy = new DijkstraPathingStrategy();
        var tree = factory.Invoke(strategy, new object[] { map, new List<Army>(armies), false, neutral });
        Assert.That(tree, Is.Not.Null);
        var findRoute = (FindContinuingRoute)Delegate.CreateDelegate(typeof(FindContinuingRoute), tree, "TryFindRoute");

        var targets = map.Cast<Tile>().OrderBy(_ => random.Next()).ToList();
        targets.Insert(0, targets[targets.Count - 1]);
        var reached = 0;
        foreach (var target in targets)
        {
            new CurrentDijkstraReference().FindShortestRoute(map, armies, target, out var expected, out var expectedCost, false, admit);
            strategy.FindShortestRoute(map, armies, target, out var memoized, out var memoizedCost, false, neutral);
            Assert.That(findRoute(target, out var shared, out var sharedCost), Is.True);
            Assert.That(memoizedCost, Is.EqualTo(expectedCost), $"Memoized cost to {target.X},{target.Y}");
            Assert.That(memoized, Is.EqualTo(expected), $"Memoized route to {target.X},{target.Y}");
            Assert.That(sharedCost, Is.EqualTo(expectedCost), $"Shared cost to {target.X},{target.Y}");
            Assert.That(shared, Is.EqualTo(expected), $"Shared route to {target.X},{target.Y}");
            if (expected.Count > 0) reached++;
        }

        Assert.That(reached, Is.GreaterThan(3), "The box must admit several reachable targets");
        Assert.That(reached, Is.LessThan(targets.Count - 20), "The box and blockers must exclude targets");
    }

    [Test]
    public void ReusedSearchStorageKeepsInterleavedTreesAndSearchesExact()
    {
        var random = new Random(77);
        var terrain = new[] { "Grass", "Road", "Forest", "Hill", "Mountain", "Water" };
        var map = new Tile[14, 12];
        for (int x = 0; x < 14; x++)
            for (int y = 0; y < 12; y++)
                map[x, y] = new Tile { X = x, Y = y, Terrain = Terrain.Create(ModFactory.FindTerrainInfo(terrain[random.Next(terrain.Length)])) };
        World.CreateWorld(map);
        var player = Game.Current.GetCurrentPlayer();
        var enemy = Game.Current.Players.First(value => value != player);
        map[6, 6].Terrain = Terrain.Create(ModFactory.FindTerrainInfo("Grass"));
        enemy.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), map[6, 6]);
        var stacks = new List<List<Army>>();
        foreach (var point in new[] { (1, 1), (12, 10), (7, 2) })
        {
            map[point.Item1, point.Item2].Terrain = Terrain.Create(ModFactory.FindTerrainInfo("Grass"));
            stacks.Add(new List<Army> { player.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), map[point.Item1, point.Item2]) });
        }

        var factory = typeof(DijkstraPathingStrategy).GetMethod("CreateSourceTree",
            new[] { typeof(Tile[,]), typeof(List<Army>), typeof(bool) });
        var strategy = new DijkstraPathingStrategy();
        var targets = map.Cast<Tile>().OrderBy(_ => random.Next()).Take(40).ToList();
        for (var round = 0; round < 3; round++)
        {
            foreach (var ignoreClan in new[] { false, true })
            {
                // Two live trees and standalone searches interleave; a released tree's storage feeds the next round.
                var trees = stacks.Take(2).Select(armies => factory == null ? null : factory.Invoke(strategy, new object[] { map, new List<Army>(armies), ignoreClan })).ToList();
                foreach (var target in targets)
                {
                    for (var s = 0; s < stacks.Count; s++)
                    {
                        new EagerDijkstraReference().FindShortestRoute(map, stacks[s], target, out var expected, out var expectedCost, ignoreClan);
                        strategy.FindShortestRoute(map, stacks[s], target, out var actual, out var actualCost, ignoreClan);
                        Assert.That(actualCost, Is.EqualTo(expectedCost));
                        Assert.That(actual, Is.EqualTo(expected), $"Standalone {s} to {target.X},{target.Y}");
                        if (s >= trees.Count || trees[s] == null) continue;
                        var findRoute = (FindContinuingRoute)Delegate.CreateDelegate(typeof(FindContinuingRoute), trees[s], "TryFindRoute");
                        if (!findRoute(target, out var shared, out var sharedCost)) continue;
                        Assert.That(sharedCost, Is.EqualTo(expectedCost));
                        Assert.That(shared, Is.EqualTo(expected), $"Tree {s} to {target.X},{target.Y}");
                    }
                }

                foreach (var tree in trees)
                    tree?.GetType().GetMethod("Release")?.Invoke(tree, null);
            }
        }
    }

    [Test]
    public void RepeatedStandaloneSearchDoesNotAllocateMapSizedGraph()
    {
        var map = new Tile[40, 40];
        for (int x = 0; x < 40; x++)
            for (int y = 0; y < 40; y++)
                map[x, y] = new Tile { X = x, Y = y, Terrain = Terrain.Create(ModFactory.FindTerrainInfo("Grass")) };
        World.CreateWorld(map);
        var armies = new List<Army> { Game.Current.GetCurrentPlayer().ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), map[0, 0]) };
        var strategy = new DijkstraPathingStrategy();
        for (var i = 0; i < 3; i++)
            strategy.FindShortestRoute(map, armies, map[39, 39], out _, out _, false);

        var before = GC.GetAllocatedBytesForCurrentThread();
        strategy.FindShortestRoute(map, armies, map[39, 39], out var route, out _, false);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        TestContext.Out.WriteLine($"Standalone search allocated {allocated} bytes");
        Assert.That(route.Count, Is.EqualTo(40));
        // A fresh graph alone needs a node reference per cell (12.8 KB) plus a node object per settled cell.
        Assert.That(allocated, Is.LessThan(map.Length * 8));
    }

    [TestCase("LightInfantry", 31)]
    [TestCase("LightInfantry", 32)]
    [TestCase("Pegasus", 33)]
    [TestCase("Navy", 34)]
    [TestCase("Mounted", 35)]
    public void ClanRoutesAnsweredByIgnoreClanTreeMatchIndependentClanSearch(string kind, int seed)
    {
        // Answers come only from the ignore-clan tree's pops before any city, foreign stack or dead resident changes
        // the clan search, so every answer must equal an independent clan-respecting search.
        var random = new Random(seed);
        var terrain = new[] { "Grass", "Road", "Forest", "Hill", "Mountain", "Water" };
        var map = new Tile[16, 14];
        for (int x = 0; x < 16; x++)
            for (int y = 0; y < 14; y++)
                map[x, y] = new Tile { X = x, Y = y, Terrain = Terrain.Create(ModFactory.FindTerrainInfo(terrain[random.Next(terrain.Length)])) };
        World.CreateWorld(map);
        var player = Game.Current.GetCurrentPlayer();
        var enemy = Game.Current.Players.First(value => value != player);
        var source = map[4, 7];
        if (kind == "Navy")
        {
            for (int x = 1; x <= 14; x++)
                for (int y = 2; y <= 12; y++)
                    if (random.Next(5) != 0)
                        map[x, y].Terrain = Terrain.Create(ModFactory.FindTerrainInfo("Water"));
            source.Terrain = Terrain.Create(ModFactory.FindTerrainInfo("Water"));
            // Own and foreign ships: the naval rule boards only same-clan ships unless clans are ignored.
            map[9, 4].Terrain = Terrain.Create(ModFactory.FindTerrainInfo("Water"));
            player.ConscriptArmy(ModFactory.FindArmyInfo("Navy"), map[9, 4]);
            map[11, 9].Terrain = Terrain.Create(ModFactory.FindTerrainInfo("Water"));
            enemy.ConscriptArmy(ModFactory.FindArmyInfo("Navy"), map[11, 9]);
        }
        else
        {
            source.Terrain = Terrain.Create(ModFactory.FindTerrainInfo("Grass"));
        }

        var mover = player.ConscriptArmy(ModFactory.FindArmyInfo(kind == "Mounted" ? "Pegasus" : kind), source);
        var armies = new List<Army> { mover };
        if (kind == "Mounted") armies.Add(player.HireHero(source));

        foreach (var (corner, owner) in new[] { (map[1, 1], player), (map[12, 5], enemy) })
        {
            var city = City.Create(new Wism.Client.Modules.Infos.CityInfo
            {
                ShortName = "Clan" + corner.X, DisplayName = "Clan" + corner.X, Income = 20,
                ProductionInfos = Array.Empty<Wism.Client.Modules.Infos.ProductionInfo>()
            });
            World.Current.AddCity(city, corner);
            owner.ClaimCity(city);
        }

        foreach (var point in new[] { (14, 12), (9, 1) })
        {
            map[point.Item1, point.Item2].Terrain = Terrain.Create(ModFactory.FindTerrainInfo("Grass"));
            enemy.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), map[point.Item1, point.Item2]);
        }

        map[7, 11].Terrain = Terrain.Create(ModFactory.FindTerrainInfo("Grass"));
        player.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), map[7, 11]);
        map[13, 8].Terrain = Terrain.Create(ModFactory.FindTerrainInfo("Grass"));
        player.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), map[13, 8]).Kill();

        var factory = typeof(DijkstraPathingStrategy).GetMethod("CreateSourceTree",
            new[] { typeof(Tile[,]), typeof(List<Army>), typeof(bool) });
        var tree = factory!.Invoke(new DijkstraPathingStrategy(), new object[] { map, new List<Army>(armies), true });
        Assert.That(tree, Is.Not.Null);
        Assert.That(tree!.GetType().GetMethod("TryFindClanRoute"), Is.Not.Null, "Clan routes from ignore-clan trees are required");
        var findRoute = (FindContinuingRoute)Delegate.CreateDelegate(typeof(FindContinuingRoute), tree, "TryFindRoute");
        var findClanRoute = (FindContinuingRoute)Delegate.CreateDelegate(typeof(FindContinuingRoute), tree, "TryFindClanRoute");

        var targets = map.Cast<Tile>().OrderBy(_ => random.Next()).ToList();
        int answered = 0, declined = 0, reached = 0;
        for (var i = 0; i < targets.Count; i++)
        {
            var target = targets[i];
            // Ignore-clan queries advance the tree between clan queries, as attack-position lookups do.
            if (i % 3 == 0)
            {
                new EagerDijkstraReference().FindShortestRoute(map, armies, target, out var expectedIgnore, out var expectedIgnoreCost, true);
                if (findRoute(target, out var sharedIgnore, out var sharedIgnoreCost))
                {
                    Assert.That(sharedIgnoreCost, Is.EqualTo(expectedIgnoreCost));
                    Assert.That(sharedIgnore, Is.EqualTo(expectedIgnore), $"Ignore-clan route to {target.X},{target.Y}");
                }
            }

            new EagerDijkstraReference().FindShortestRoute(map, armies, target, out var expected, out var expectedCost, false);
            if (!findClanRoute(target, out var shared, out var sharedCost))
            {
                declined++;
                continue;
            }

            answered++;
            if (expected.Count > 0) reached++;
            Assert.That(sharedCost, Is.EqualTo(expectedCost), $"Clan cost to {target.X},{target.Y}");
            Assert.That(shared, Is.EqualTo(expected), $"Clan route to {target.X},{target.Y}");
        }

        TestContext.Out.WriteLine($"answered={answered} reached={reached} declined={declined}");
        Assert.That(reached, Is.GreaterThan(5), "Nearby clan targets must be answered from the shared tree");
        Assert.That(declined, Is.GreaterThan(5), "Targets beyond the first clan difference must be declined");
    }
    private delegate bool FindContinuingRoute(Tile target, out IList<Tile> route, out float cost);

    [TestCase("LightInfantry")]
    [TestCase("Pegasus")]
    [TestCase("Navy")]
    [TestCase("HeroPegasus")]
    public void OpenTileTraversalMatchesUncachedSearchIncludingEmptyResidentPruning(string kind)
    {
        foreach (var ignoreClan in new[] { false, true })
        {
            var cached = RunOpenTileScenario(kind, ignoreClan, false);
            var uncached = RunOpenTileScenario(kind, ignoreClan, true);
            Assert.That(cached.Routes, Is.EqualTo(uncached.Routes), $"{kind} ignoreClan={ignoreClan} routes");
            Assert.That(cached.Costs, Is.EqualTo(uncached.Costs), $"{kind} ignoreClan={ignoreClan} costs");
            Assert.That(cached.Reference, Is.EqualTo(uncached.Routes.Take(cached.Reference.Count)), $"{kind} ignoreClan={ignoreClan} eager reference");
            // Empty resident lists are pruned to null when the naval rule inspects them; both arms must prune alike.
            Assert.That(cached.Pruned, Is.EqualTo(uncached.Pruned), $"{kind} ignoreClan={ignoreClan} pruning");
            if (kind == "LightInfantry") Assert.That(uncached.Pruned, Is.Not.Empty, "Scenario must exercise empty-resident pruning.");
        }
    }

    private sealed class EquivalentCompositeTraversal : Wism.Client.Core.Armies.TerrainTraversalStrategies.CompositeTraversalStrategy
    {
        public EquivalentCompositeTraversal() : base(CreateDefault().Strategies)
        {
        }
    }

    private static (List<string> Routes, List<float> Costs, List<string> Reference, List<string> Pruned) RunOpenTileScenario(
        string kind, bool ignoreClan, bool disableCache)
    {
        Game.CreateDefaultGame();
        if (disableCache) Game.Current.TraversalStrategy = new EquivalentCompositeTraversal();
        var random = new Random(4242);
        var terrain = new[] { "Grass", "Road", "Forest", "Hill", "Mountain", "Water", "Swamp" };
        var map = new Tile[16, 14];
        for (int x = 0; x < 16; x++)
            for (int y = 0; y < 14; y++)
            {
                var info = ModFactory.FindTerrainInfo(terrain[random.Next(terrain.Length)]) ?? ModFactory.FindTerrainInfo("Grass");
                map[x, y] = new Tile { X = x, Y = y, Terrain = Terrain.Create(info) };
            }
        World.CreateWorld(map);
        var player = Game.Current.GetCurrentPlayer();
        var enemy = Game.Current.Players.First(value => value != player);
        var source = map[2, 2];
        source.Terrain = Terrain.Create(ModFactory.FindTerrainInfo(kind == "Navy" ? "Water" : "Grass"));
        var armies = new List<Army>();
        if (kind == "HeroPegasus")
        {
            armies.Add(player.HireHero(source));
            armies.Add(player.ConscriptArmy(ModFactory.FindArmyInfo("Pegasus"), source));
        }
        else
        {
            armies.Add(player.ConscriptArmy(ModFactory.FindArmyInfo(kind), source));
        }

        map[9, 7].Terrain = Terrain.Create(ModFactory.FindTerrainInfo("Grass"));
        enemy.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), map[9, 7]);
        map[5, 10].Terrain = Terrain.Create(ModFactory.FindTerrainInfo("Water"));
        player.ConscriptArmy(ModFactory.FindArmyInfo("Navy"), map[5, 10]);
        var empties = new List<Tile>();
        for (var i = 0; i < 40; i++)
        {
            var tile = map[random.Next(16), random.Next(14)];
            if (tile.Armies == null) { tile.Armies = new List<Army>(); empties.Add(tile); }
        }

        var targets = map.Cast<Tile>().OrderBy(_ => random.Next()).Take(30).ToList();
        var routes = new List<string>();
        var costs = new List<float>();
        var strategy = new DijkstraPathingStrategy();
        foreach (var target in targets)
        {
            strategy.FindShortestRoute(map, armies, target, out var route, out var cost, ignoreClan);
            routes.Add(Describe(route));
            costs.Add(cost);
        }

        var tree = CreateContinuingSearch(map, armies, ignoreClan);
        foreach (var target in targets)
        {
            tree(target, out var route, out _);
            routes.Add(Describe(route));
        }

        var pruned = empties.Where(tile => tile.Armies == null).Select(tile => $"{tile.X},{tile.Y}").ToList();
        var reference = new List<string>();
        foreach (var target in targets)
        {
            new EagerDijkstraReference().FindShortestRoute(map, armies, target, out var route, out _, ignoreClan);
            reference.Add(Describe(route));
        }
        return (routes, costs, reference, pruned);
    }

    private static string Describe(IList<Tile> route) =>
        route == null ? "null" : string.Join(";", route.Select(tile => $"{tile.X},{tile.Y}"));
    [Test]
    public void OpenTilesShareOneTraversalCheckPerTerrainInSearchGraph()
    {
        var map = new Tile[30, 30];
        var grass = ModFactory.FindTerrainInfo("Grass");
        var forest = ModFactory.FindTerrainInfo("Forest");
        for (int x = 0; x < 30; x++)
            for (int y = 0; y < 30; y++)
                map[x, y] = new Tile { X = x, Y = y, Terrain = Terrain.Create((x + y) % 3 == 0 ? forest : grass) };
        World.CreateWorld(map);
        var armies = new List<Army> { Game.Current.GetCurrentPlayer().ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), map[0, 0]) };
        var factory = typeof(DijkstraPathingStrategy).GetMethod("CreateSourceTree",
            new[] { typeof(Tile[,]), typeof(List<Army>), typeof(bool) });
        Assert.That(factory, Is.Not.Null);
        var tree = factory!.Invoke(new DijkstraPathingStrategy(), new object[] { map, armies, false });
        var findRoute = (FindContinuingRoute)Delegate.CreateDelegate(typeof(FindContinuingRoute), tree!, "TryFindRoute");
        Assert.That(findRoute(map[29, 29], out var route, out _), Is.True);
        Assert.That(route.Count, Is.GreaterThan(29));

        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var graph = tree!.GetType().GetField("graph", flags)!.GetValue(tree);
        var cached = graph!.GetType().GetField("openTerrainCount", flags);
        // Hundreds of open tiles were admitted; with a per-terrain answer only two full traversal checks are needed.
        Assert.That(cached, Is.Not.Null, "Open-tile traversal is evaluated per tile instead of per terrain.");
        Assert.That(cached!.GetValue(graph), Is.EqualTo(2));
        tree.GetType().GetMethod("Release")!.Invoke(tree, null);
    }

    private static FindContinuingRoute CreateContinuingSearch(Tile[,] map, List<Army> armies, bool ignoreClan)
    {
        var strategy = new DijkstraPathingStrategy();
        var factory = typeof(DijkstraPathingStrategy).GetMethod("CreateSourceTree",
            new[] { typeof(Tile[,]), typeof(List<Army>), typeof(bool) });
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
