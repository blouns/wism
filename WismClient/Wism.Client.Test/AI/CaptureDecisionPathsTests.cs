using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Wism.Client.AI.Framework;
using Wism.Client.Core;
using Wism.Client.Diagnostics;
using Wism.Client.MapObjects;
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

        private static IPathingStrategy Create(Action release = null)
        {
            var type = typeof(AiController).Assembly.GetType("Wism.Client.AI.Services.CaptureDecisionPaths");
            Assert.That(type, Is.Not.Null, "Requires the candidate; no baseline gameplay-failure claim");
            return (IPathingStrategy)Activator.CreateInstance(type,
                BindingFlags.Instance | BindingFlags.NonPublic, null,
                new object[] { new DijkstraPathingStrategy(), release }, null);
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

        [TestCase("order")]
        [TestCase("subset")]
        [TestCase("target")]
        [TestCase("map")]
        [TestCase("ignoreClan")]
        public void DifferentQueryDoesNotReuseAnotherRoute(string dimension)
        {
            var cache = Create();
            using ((IDisposable)cache)
            {
                cache.FindShortestRoute(map, armies, target, out _, out _, true);
                var changedArmies = dimension == "order" ? armies.AsEnumerable().Reverse().ToList()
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
