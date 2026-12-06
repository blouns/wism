using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Wism.Client.Commands.Armies;
using Wism.Client.Commands;
using Wism.Client.Data;
using Wism.Client.Data.Entities.Army;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Pathing;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.Unit;

[TestFixture]
public sealed class QueuedMoveCapacityTests
{
    [TestCase(true, true, false)]
    [TestCase(false, true, false)]
    [TestCase(true, false, false)]
    [TestCase(true, true, true)]
    [TestCase(false, true, true)]
    [TestCase(true, false, true)]
    public void QueuedRouteRespectsChangedCapacityWithoutChangingHumanMovement(bool revalidate, bool detour, bool aStar)
    {
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        Game.CreateDefaultGame();
        Game.Current.PathingStrategy = aStar ? new AStarPathingStrategy() : new DijkstraPathingStrategy();
        var map = new Tile[7, 3];
        for (int x = 0; x < 7; x++)
            for (int y = 0; y < 3; y++)
                map[x, y] = new Tile { X = x, Y = y,
                    Terrain = Terrain.Create(ModFactory.FindTerrainInfo(y == 1 || detour ? "Grass" : "Water")) };
        World.CreateWorld(map);
        var player = Game.Current.GetCurrentPlayer();
        var armies = new List<Army>();
        for (int i = 0; i < 5; i++)
        {
            var army = player.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), map[0, 1]);
            army.MovesRemaining = 100;
            armies.Add(army);
        }
        var controller = TestUtilities.CreateArmyController();
        var command = new MoveOnceCommand(controller, armies, 6, 1) {
            Path = Enumerable.Range(0, 7).Select(x => map[x, 1]).ToList(),
            RevalidateFriendlyCapacity = revalidate
        };
        // The command was planned before the other stack arrived on its route.
        for (int i = 0; i < 5; i++)
            player.ConscriptArmy(ModFactory.FindArmyInfo("HeavyInfantry"), map[3, 1]);
        controller.SelectArmy(armies);
        var visited = new HashSet<Tile> { armies[0].Tile };
        var result = ActionState.InProgress;
        for (int step = 0; step < 30 && result == ActionState.InProgress; step++)
        {
            var before = armies[0].Tile;
            result = command.Execute();
            if (armies[0].Tile != before)
                Assert.That(visited.Add(armies[0].Tile), Is.True, "Must not double back.");
            Assert.That(map.Cast<Tile>().All(t => t.GetAllArmies().Count <= Army.MaxArmies), Is.True);
        }
        Assert.That(result, Is.EqualTo(revalidate && detour ? ActionState.Succeeded : ActionState.Failed));
        Assert.That(armies.All(a => a.Tile == (revalidate && detour ? map[6, 1] : revalidate ? map[0, 1] : map[2, 1])), Is.True);
        if (revalidate && !detour)
        {
            Assert.That(armies.All(a => a.MovesRemaining == 100), Is.True, "No route must not spend movement.");
            Assert.That(command.Execute(), Is.EqualTo(ActionState.Failed), "Retry must remain safe.");
        }
        var saved = (MoveCommandEntity)CommandPersistence.SnapshotCommands(new List<Command> { command })[0];
        Assert.Multiple(() => {
            Assert.That(saved.TargetX, Is.EqualTo(6));
            Assert.That(saved.TargetY, Is.EqualTo(1));
            Assert.That(saved.RevalidateFriendlyCapacity, Is.EqualTo(revalidate));
            Assert.That(saved.RouteChecked, Is.EqualTo(command.RouteChecked));
            Assert.That(saved.RouteRevalidationFailed, Is.EqualTo(revalidate && !detour));
        });
    }

    [Test]
    public void CapacityReplanUsesCostNeutralAdmissionWithUnchangedRoute()
    {
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        Game.CreateDefaultGame();
        var recorder = new RecordingStrategy();
        Game.Current.PathingStrategy = recorder;
        var random = new Random(77);
        var terrain = new[] { "Grass", "Road", "Forest", "Hill", "Grass", "Road" };
        var map = new Tile[12, 7];
        for (int x = 0; x < 12; x++)
            for (int y = 0; y < 7; y++)
                map[x, y] = new Tile { X = x, Y = y,
                    Terrain = Terrain.Create(ModFactory.FindTerrainInfo(y == 3 ? "Road" : terrain[random.Next(terrain.Length)])) };
        World.CreateWorld(map);
        var player = Game.Current.GetCurrentPlayer();
        var armies = new List<Army>();
        for (int i = 0; i < 4; i++)
        {
            var army = player.ConscriptArmy(ModFactory.FindArmyInfo(i == 0 ? "Pegasus" : "LightInfantry"), map[0, 3]);
            army.MovesRemaining = 100;
            armies.Add(army);
        }
        var controller = TestUtilities.CreateArmyController();
        var command = new MoveOnceCommand(controller, armies, 11, 3) {
            Path = Enumerable.Range(0, 12).Select(x => map[x, 3]).ToList(),
            RevalidateFriendlyCapacity = true
        };
        // Stacks that arrived after planning block the road and one detour tile.
        foreach (var blocked in new[] { map[5, 3], map[5, 2] })
            for (int i = 0; i < 6; i++)
                player.ConscriptArmy(ModFactory.FindArmyInfo("HeavyInfantry"), blocked);
        controller.SelectArmy(armies);

        command.Execute();

        Assert.That(recorder.Admission, Is.Not.Null, "The blocked route must be replanned");
        var isCostNeutral = typeof(DijkstraPathingStrategy).Assembly
            .GetType("Wism.Client.Pathing.CostNeutralTileAdmission")
            ?.GetMethod("IsCostNeutral", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        Assert.That(isCostNeutral, Is.Not.Null);
        Assert.That(isCostNeutral!.Invoke(null, new object[] { recorder.Admission }), Is.True,
            "A read-only room check lets the replan memoize per-terrain movement costs");
        Assert.That(recorder.Route, Is.EqualTo(recorder.Expected));
        Assert.That(recorder.Cost, Is.EqualTo(recorder.ExpectedCost));
        Assert.That(recorder.Route!.Count, Is.GreaterThan(1));
        Assert.That(recorder.Route.Contains(map[5, 3]) || recorder.Route.Contains(map[5, 2]), Is.False);
    }

    private sealed class RecordingStrategy : IConstrainedPathingStrategy
    {
        private readonly DijkstraPathingStrategy inner = new DijkstraPathingStrategy();
        public Predicate<Tile>? Admission;
        public IList<Tile>? Expected;
        public float ExpectedCost;
        public IList<Tile>? Route;
        public float Cost;

        public void FindShortestRoute(Tile[,] map, List<Army> armies, Tile target, out IList<Tile> route,
            out float distance, bool ignoreClan = false)
        {
            this.inner.FindShortestRoute(map, armies, target, out route, out distance, ignoreClan);
        }

        public void FindShortestRoute(Tile[,] map, List<Army> armies, Tile target, out IList<Tile> route,
            out float distance, bool ignoreClan, Predicate<Tile> admitTile)
        {
            if (admitTile != null)
            {
                // The command's former inline predicate, evaluated from the same state.
                var origin = armies[0].Tile;
                var count = armies.Count;
                new DijkstraPathingStrategy().FindShortestRoute(map, armies, target, out var expected, out this.ExpectedCost,
                    ignoreClan, tile => tile == origin || tile.HasRoom(count));
                this.Expected = expected;
            }

            this.inner.FindShortestRoute(map, armies, target, out route, out distance, ignoreClan, admitTile);
            if (admitTile == null) return;
            this.Admission = admitTile;
            this.Route = new List<Tile>(route);
            this.Cost = distance;
        }
    }
}