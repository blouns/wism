using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Wism.Client.AI.Framework;
using Wism.Client.Core;
using Wism.Client.Diagnostics;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;
using Wism.Client.Pathing;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.AI
{
    // Source-only draft: real routing, small cache-contract checks, not native qualification.
    [TestFixture]
    public class CaptureDecisionPathsTests
    {
        private Tile[,] map;
        private List<Army> armies;
        private Tile target;
        private PerformanceProbe previous;
        private PerformanceProbe probe;

        [SetUp]
        public void SetUp()
        {
            var controllers = TestUtilities.CreateControllerProvider();
            TestUtilities.NewGame(controllers, TestUtilities.DefaultTestWorld);
            map = World.Current.Map;
            Assert.That(map.GetLength(0), Is.GreaterThan(7));
            Assert.That(map.GetLength(1), Is.GreaterThan(4));
            var player = Game.Current.Players[0];
            armies = new List<Army> {
                player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), map[3, 4]),
                player.ConscriptArmy(ArmyInfo.GetArmyInfo("HeavyInfantry"), map[3, 4])
            };
            target = map[7, 4];
            Assert.That(armies.All(a => ReferenceEquals(a.Tile, map[3, 4])), Is.True);
            previous = PerformanceProbe.Current;
            probe = new PerformanceProbe(_ => { });
            PerformanceProbe.Current = probe;
        }

        [TearDown]
        public void TearDown() { PerformanceProbe.Current = previous; }

        private static IPathingStrategy Create(Action release = null, IPathingStrategy inner = null)
        {
            var type = typeof(AiController).Assembly.GetType("Wism.Client.AI.Services.CaptureDecisionPaths");
            Assert.That(type, Is.Not.Null, "Requires the candidate; no baseline gameplay-failure claim");
            return (IPathingStrategy)Activator.CreateInstance(type,
                BindingFlags.Instance | BindingFlags.NonPublic, null,
                new object[] { inner ?? new DijkstraPathingStrategy(), release }, null);
        }

        [Test]
        public void AStarWrapperSharesSourceSearchWithExactRoutes()
        {
            // Shipped checkpoints configure AStarPathingStrategy; it must get the same continued search.
            var targets = new[] { map[7, 4], map[6, 4], map[0, 0], map[map.GetLength(0) - 1, map.GetLength(1) - 1] };
            var expected = new List<(IList<Tile> Route, float Cost)>();
            foreach (var each in targets)
            {
                new AStarPathingStrategy().FindShortestRoute(map, armies, each, out var route, out var cost, true);
                expected.Add((route, cost));
            }
            var independentExpansions = probe.ExpandedNodes;
            probe.ResetPaths();

            var cache = Create(inner: new AStarPathingStrategy());
            using ((IDisposable)cache)
            {
                for (var i = 0; i < targets.Length; i++)
                {
                    cache.FindShortestRoute(map, armies, targets[i], out var actual, out var actualCost, true);
                    Assert.That(actual, Is.EqualTo(expected[i].Route), $"Route {i}");
                    Assert.That(actualCost, Is.EqualTo(expected[i].Cost), $"Cost {i}");
                }
            }

            TestContext.Out.WriteLine($"AStar independent expansions={independentExpansions}; cached={probe.ExpandedNodes}");
            Assert.That(probe.ExpandedNodes, Is.LessThan(independentExpansions));
        }

        [Test]
        public void RepeatedQueryPreservesExactRouteCostAndIndependentReturnedList()
        {
            new DijkstraPathingStrategy().FindShortestRoute(map, armies, target,
                out var expected, out var expectedCost, true);
            Assert.That(expected, Is.Not.Empty, "The fixture must have a real combat route");
            probe.ResetPaths();
            var cache = Create();
            using ((IDisposable)cache)
            {
                cache.FindShortestRoute(map, armies, target, out var first, out var cost, true);
                Assert.That(first, Is.EqualTo(expected));
                Assert.That(cost, Is.EqualTo(expectedCost));
                first.Clear();
                cache.FindShortestRoute(map, armies, target, out var second, out cost, true);
                Assert.That(probe.PathQueries, Is.EqualTo(1));
                Assert.That(second, Is.EqualTo(expected));
                Assert.That(cost, Is.EqualTo(expectedCost));
            }
        }

        [Test]
        public void RepeatedHitsAllocateOnlyTheCallerOwnedRoute()
        {
            var cache = Create();
            using ((IDisposable)cache)
            {
                var subset = armies.Take(1).ToList();
                cache.FindShortestRoute(map, subset, target, out var subsetRoute, out var subsetCost, true);
                cache.FindShortestRoute(map, armies, target, out var route, out _, true);
                // A shorter key after a longer lookup must still match exactly and only itself.
                cache.FindShortestRoute(map, subset, target, out var again, out var againCost, true);
                Assert.That(probe.PathQueries, Is.EqualTo(2));
                Assert.That(again, Is.EqualTo(subsetRoute));
                Assert.That(againCost, Is.EqualTo(subsetCost));

                var routeTiles = route.ToArray();
                const int Hits = 200;
                for (var i = 0; i < 20; i++)
                {
                    cache.FindShortestRoute(map, armies, target, out _, out _, true);
                    GC.KeepAlive(new List<Tile>(routeTiles));
                }

                var before = GC.GetAllocatedBytesForCurrentThread();
                for (var i = 0; i < Hits; i++) GC.KeepAlive(new List<Tile>(routeTiles));
                var ownedCopyBytes = GC.GetAllocatedBytesForCurrentThread() - before;

                before = GC.GetAllocatedBytesForCurrentThread();
                for (var i = 0; i < Hits; i++) cache.FindShortestRoute(map, armies, target, out _, out _, true);
                var hitBytes = GC.GetAllocatedBytesForCurrentThread() - before;

                TestContext.Out.WriteLine($"hit bytes/call={hitBytes / Hits}; owned copy bytes/call={ownedCopyBytes / Hits}");
                Assert.That(probe.PathQueries, Is.EqualTo(2));
                Assert.That(hitBytes, Is.LessThanOrEqualTo(ownedCopyBytes + (Hits * 8)),
                    "A cache hit should allocate only the list it hands to the caller");
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ReorderedStackReusesExactRouteFromBuiltInRouting(bool ignoreClan)
        {
            // The command phase lists a bid's stack in another order than the bid phase did.
            var stack = new List<Army>(armies) { Game.Current.Players[0].HireHero(map[3, 4]) };
            var reordered = stack.AsEnumerable().Reverse().ToList();
            var targets = new[] { target, map[6, 4], map[0, 0] };
            var expected = new List<(IList<Tile> Route, float Cost)>();
            foreach (var each in targets)
            {
                new DijkstraPathingStrategy().FindShortestRoute(map, reordered, each, out var route, out var cost, ignoreClan);
                expected.Add((route, cost));
            }
            probe.ResetPaths();

            var cache = Create(inner: new AStarPathingStrategy());
            using ((IDisposable)cache)
            {
                foreach (var each in targets) cache.FindShortestRoute(map, stack, each, out _, out _, ignoreClan);
                var queries = probe.PathQueries;
                var expansions = probe.ExpandedNodes;
                for (var i = 0; i < targets.Length; i++)
                {
                    cache.FindShortestRoute(map, reordered, targets[i], out var actual, out var actualCost, ignoreClan);
                    Assert.That(actual, Is.EqualTo(expected[i].Route), $"Route {i}");
                    Assert.That(actualCost, Is.EqualTo(expected[i].Cost), $"Cost {i}");
                }
                Assert.That(probe.PathQueries, Is.EqualTo(queries), "Reordered stack must hit the cached routes");
                Assert.That(probe.ExpandedNodes, Is.EqualTo(expansions));
            }
        }

        [Test]
        public void ReorderedStackKeepsExactKeyWithCustomRouting()
        {
            var cache = Create(inner: new ForwardingStrategy());
            using ((IDisposable)cache)
            {
                cache.FindShortestRoute(map, armies, target, out _, out _, true);
                cache.FindShortestRoute(map, armies.AsEnumerable().Reverse().ToList(), target, out _, out _, true);
                Assert.That(probe.PathQueries, Is.EqualTo(2), "Custom routing may depend on stack order");
            }
        }

        private sealed class ForwardingStrategy : IPathingStrategy
        {
            public void FindShortestRoute(Tile[,] map, List<Army> armies, Tile target,
                out IList<Tile> fastestRoute, out float distance, bool ignoreClan = false)
            {
                new DijkstraPathingStrategy().FindShortestRoute(map, armies, target, out fastestRoute, out distance, ignoreClan);
            }
        }

        [TestCase("duplicates")]
        [TestCase("subset")]
        [TestCase("target")]
        [TestCase("map")]
        [TestCase("ignoreClan")]
        public void DifferentQueryDoesNotReuseAnotherRoute(string dimension)
        {
            var cache = Create();
            using ((IDisposable)cache)
            {
                var first = dimension == "duplicates" ? new List<Army> { armies[0], armies[0], armies[1] } : armies;
                cache.FindShortestRoute(map, first, target, out _, out _, true);
                // Same armies and count, different multiplicity.
                var changedArmies = dimension == "duplicates" ? new List<Army> { armies[0], armies[1], armies[1] }
                    : dimension == "subset" ? armies.Take(1).ToList() : armies;
                var changedTarget = dimension == "target" ? map[6, 4] : target;
                var changedMap = dimension == "map" ? (Tile[,])map.Clone() : map;
                var ignore = dimension != "ignoreClan";
                cache.FindShortestRoute(changedMap, changedArmies, changedTarget,
                    out var actual, out var actualCost, ignore);
                Assert.That(probe.PathQueries, Is.EqualTo(2));
                new DijkstraPathingStrategy().FindShortestRoute(changedMap, changedArmies, changedTarget,
                    out var expected, out var expectedCost, ignore);
                Assert.That(actual, Is.EqualTo(expected));
                Assert.That(actualCost, Is.EqualTo(expectedCost));
            }
        }

        [Test]
        public void SameStackDifferentTargetsMatchIndependentRoutesWithFewerExpansions()
        {
            var targets = new[] { map[7, 4], map[6, 4], map[0, 0], map[map.GetLength(0) - 1, map.GetLength(1) - 1], map[0, map.GetLength(1) - 1] };
            var expected = new List<(IList<Tile> Route, float Cost)>();
            foreach (var each in targets)
            {
                new DijkstraPathingStrategy().FindShortestRoute(map, armies, each, out var route, out var cost, true);
                expected.Add((route, cost));
            }
            var independentExpansions = probe.ExpandedNodes;
            probe.ResetPaths();

            var cache = Create();
            long cachedExpansions;
            using ((IDisposable)cache)
            {
                var callerList = new List<Army>(armies);
                for (var i = 0; i < targets.Length - 1; i++)
                {
                    cache.FindShortestRoute(map, callerList, targets[i], out var actual, out var actualCost, true);
                    Assert.That(actual, Is.EqualTo(expected[i].Route), $"Route {i}");
                    Assert.That(actualCost, Is.EqualTo(expected[i].Cost), $"Cost {i}");
                }
                // The caller reusing its list must not alter a retained search.
                callerList.RemoveAt(1);
                cache.FindShortestRoute(map, armies, targets.Last(), out var late, out var lateCost, true);
                Assert.That(late, Is.EqualTo(expected.Last().Route));
                Assert.That(lateCost, Is.EqualTo(expected.Last().Cost));
                cachedExpansions = probe.ExpandedNodes;
            }

            TestContext.Out.WriteLine($"Independent expansions={independentExpansions}; cached expansions={cachedExpansions}");
            Assert.That(cachedExpansions, Is.LessThan(independentExpansions));
        }

        [Test]
        public void FallbackTargetsDoNotEvictAReusableSearch()
        {
            var openMap = new Tile[12, 8];
            var grass = Terrain.Create(ModFactory.FindTerrainInfo("Grass"));
            for (var x = 0; x < openMap.GetLength(0); x++)
                for (var y = 0; y < openMap.GetLength(1); y++)
                    openMap[x, y] = new Tile { X = x, Y = y, Terrain = grass };
            World.CreateWorld(openMap);
            var player = Game.Current.GetCurrentPlayer();
            var stack = new List<Army>
            {
                player.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), openMap[2, 2])
            };
            var near = openMap[3, 2];
            var far = openMap[9, 2];
            new DijkstraPathingStrategy().FindShortestRoute(openMap, stack, near,
                out var expected, out var expectedCost, true);
            Assert.That(expected, Is.Not.Empty);

            var water = new Tile { X = 10, Y = 2, Terrain = Terrain.Create(ModFactory.FindTerrainInfo("Water")) };
            Assert.That(water.CanTraverseHere(stack, true), Is.False);
            var cache = Create();
            using ((IDisposable)cache)
            {
                cache.FindShortestRoute(openMap, stack, far, out var farRoute, out _, true);
                Assert.That(farRoute, Is.Not.Empty);
                for (var i = 0; i < 8; i++)
                {
                    var fallbackMap = (Tile[,])openMap.Clone();
                    fallbackMap[water.X, water.Y] = water;
                    cache.FindShortestRoute(fallbackMap, stack, water, out _, out _, true);
                }

                probe.ResetPaths();
                cache.FindShortestRoute(openMap, stack, near, out var actual, out var actualCost, true);
                Assert.That(actual, Is.EqualTo(expected));
                Assert.That(actualCost, Is.EqualTo(expectedCost));
                Assert.That(probe.PathQueries, Is.EqualTo(1));
                Assert.That(probe.ExpandedNodes, Is.Zero, "Fallback-only searches must not evict settled work");
            }
        }

        [Test]
        public void CyclicPassesOverTenStacksReuseEverySettledSearch()
        {
            // Planning ranks every stack, then generates commands stack by stack in the same order.
            var openMap = new Tile[16, 12];
            var grass = Terrain.Create(ModFactory.FindTerrainInfo("Grass"));
            for (var x = 0; x < openMap.GetLength(0); x++)
                for (var y = 0; y < openMap.GetLength(1); y++)
                    openMap[x, y] = new Tile { X = x, Y = y, Terrain = grass };
            World.CreateWorld(openMap);
            var player = Game.Current.GetCurrentPlayer();
            var stacks = new List<List<Army>>();
            for (var i = 0; i < 10; i++)
                stacks.Add(new List<Army> { player.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), openMap[1 + i, 1 + (i % 3)]) });
            var far = openMap[15, 11];
            var near = openMap[8, 6];

            var cache = Create();
            using ((IDisposable)cache)
            {
                foreach (var stack in stacks)
                    cache.FindShortestRoute(openMap, stack, far, out _, out _, false);

                probe.ResetPaths();
                foreach (var stack in stacks)
                {
                    cache.FindShortestRoute(openMap, stack, near, out var actual, out var actualCost, false);
                    new DijkstraPathingStrategy().FindShortestRoute(openMap, stack, near, out var expected, out var expectedCost, false);
                    Assert.That(actual, Is.EqualTo(expected));
                    Assert.That(actualCost, Is.EqualTo(expectedCost));
                }
            }

            // The independent reference searches above expand nodes; the cached queries must add none.
            var reference = new PerformanceProbe(_ => { });
            PerformanceProbe.Current = reference;
            foreach (var stack in stacks)
                new DijkstraPathingStrategy().FindShortestRoute(openMap, stack, near, out _, out _, false);
            PerformanceProbe.Current = probe;
            Assert.That(probe.ExpandedNodes, Is.EqualTo(reference.ExpandedNodes),
                "Every second-pass target was already settled; a thrashing cache re-expands evicted stacks");
        }

        [Test]
        public void OverflowEvictsLeastRecentlyUsedSearchAndKeepsRefreshedOne()
        {
            // Exactness guard for the 32-search bound: a refreshed search survives, the stalest is evicted.
            var openMap = new Tile[16, 12];
            var grass = Terrain.Create(ModFactory.FindTerrainInfo("Grass"));
            for (var x = 0; x < openMap.GetLength(0); x++)
                for (var y = 0; y < openMap.GetLength(1); y++)
                    openMap[x, y] = new Tile { X = x, Y = y, Terrain = grass };
            World.CreateWorld(openMap);
            var player = Game.Current.GetCurrentPlayer();
            var stacks = new List<List<Army>>();
            for (var i = 0; i < 33; i++)
                stacks.Add(new List<Army> { player.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), openMap[1 + (i % 12), 1 + (i % 4)]) });
            var far = openMap[15, 11];
            var mid = openMap[14, 10];

            var cache = Create();
            using ((IDisposable)cache)
            {
                for (var i = 0; i < 32; i++)
                    cache.FindShortestRoute(openMap, stacks[i], far, out _, out _, false);
                // Refresh the oldest search, then overflow with a new stack.
                cache.FindShortestRoute(openMap, stacks[0], mid, out _, out _, false);
                cache.FindShortestRoute(openMap, stacks[32], far, out _, out _, false);

                foreach (var (index, evicted) in new[] { (0, false), (2, false), (1, true) })
                {
                    var target = openMap[13 - index, 9];
                    new DijkstraPathingStrategy().FindShortestRoute(openMap, stacks[index], target, out var expected, out var expectedCost, false);
                    probe.ResetPaths();
                    cache.FindShortestRoute(openMap, stacks[index], target, out var actual, out var actualCost, false);
                    Assert.That(actual, Is.EqualTo(expected), $"Route {index}");
                    Assert.That(actualCost, Is.EqualTo(expectedCost), $"Cost {index}");
                    if (evicted) Assert.That(probe.ExpandedNodes, Is.GreaterThan(0), $"Stack {index} should have been evicted");
                    else Assert.That(probe.ExpandedNodes, Is.Zero, $"Stack {index} should still be cached");
                }
            }
        }

        [Test]
        public void DisposalReleasesOnceAndNextScopeRecomputes()
        {
            var releases = 0;
            var first = Create(() => releases++);
            first.FindShortestRoute(map, armies, target, out _, out _, true);
            ((IDisposable)first).Dispose();
            ((IDisposable)first).Dispose();
            Assert.That(releases, Is.EqualTo(1));
            Assert.Throws<ObjectDisposedException>(() =>
                first.FindShortestRoute(map, armies, target, out _, out _, true));
            var second = Create();
            using ((IDisposable)second)
                second.FindShortestRoute(map, armies, target, out _, out _, true);
            Assert.That(probe.PathQueries, Is.EqualTo(2));
        }
    }
}
