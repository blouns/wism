using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Wism.Client.AI.Framework;
using Wism.Client.AI.Services;
using Wism.Client.AI.Tactical;
using Wism.Client.Commands.Armies;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;
using Wism.Client.Pathing;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.AI;

[TestFixture, NonParallelizable]
public class ControllerDetourTests
{
    private string previousDirectory;

    [SetUp]
    public void SetUp()
    {
        previousDirectory = Environment.CurrentDirectory;
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
    }

    [TearDown]
    public void TearDown() => Environment.CurrentDirectory = previousDirectory;
    [TestCase(false, true, "alternate")]
    [TestCase(true, true, "alternate")]
    public void DifferentPursuitStillMoves(bool aStar, bool both, string condition)
        => SiegeDetourUsesActualStepBudget(aStar, both, condition);

    [Test]
    public void SiegeDetourUsesActualStepBudget([Values] bool aStar, [Values] bool both,
        [Values("short","exact")] string condition)
    {
        var cp = TestUtilities.CreateControllerProvider();
        TestUtilities.NewGame(cp, TestUtilities.DefaultTestWorld);
        TestUtilities.StartTurn(cp);
        var player = Player.Create(Clan.Create(ModFactory.FindClanInfo("GreyDwarves")));
        var enemy = Player.Create(Clan.Create(ModFactory.FindClanInfo("LordBane")));
        Game.Current.Players.Clear();
        Game.Current.Players.Add(player);
        Game.Current.Players.Add(enemy);
        player.IsHuman = false;
        player.AiDifficulty = AiDifficultyTier.Lord;
        var map = new Tile[10, 6];
        for (var x = 0; x < 10; x++)
            for (var y = 0; y < 6; y++)
                map[x, y] = new Tile { Terrain = MapBuilder.TerrainKinds[
                    y == 2 && x < 7 ? "Road" : x == 2 && y != 0 ? "Water" : "Grass"] };
        MapBuilder.AffixMapObjects(map);
        World.CreateWorld(map);
        Game.Current.PathingStrategy = aStar ? new AStarPathingStrategy() : new DijkstraPathingStrategy();
        var pathing = Game.Current.PathingStrategy;
        var city = City.Create(new CityInfo { ShortName = "Objective", DisplayName = "Objective",
            Income = 20, ProductionInfos = Array.Empty<ProductionInfo>() });
        World.Current.AddCity(city, map[7, 2]);
        enemy.ClaimCity(city);
        enemy.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), city.Tile);
        var stack = new List<Army>();
        foreach (var budget in new[] { 1, 1, 1, 2, 2, 7, 7, 3 })
        {
            var unit = player.ConscriptArmy(ArmyInfo.GetArmyInfo("HeavyInfantry"), map[0,2]);
            unit.MovesRemaining = condition == "exact" ? 2 : budget;
            stack.Add(unit);
        }
        var blocker = player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), map[2,2]);
        blocker.MovesRemaining = 0;
        var logger = TestUtilities.CreateLogFactory().CreateLogger();
        if (condition == "alternate")
        {
            map[0,1].Terrain = MapBuilder.TerrainKinds["Road"];
            enemy.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), map[0,0]);
        }
        var tactical = new List<ITacticalModule> {
            new CaptureModule(cp.ArmyController, cp.CityController, GarrisonPolicy.None, logger) };
        if (both) tactical.Add(new ExterminationModule(new PathfindingService(pathing), pathing, cp.ArmyController, logger));
        var allocator = new Wism.Client.AI.Strategic.SimpleStrategicModule();
        var controller = new AiController(allocator, tactical);
        var old = Wism.Client.Diagnostics.PerformanceProbe.Current;
        var probe = new Wism.Client.Diagnostics.PerformanceProbe(_ => {});
        int released = 0;
        try
        {
            Wism.Client.Diagnostics.PerformanceProbe.Current = probe;
            for (int i=0; i<=8; i++)
            {
                if (i == 8) blocker.Kill();
                probe.ResetPaths();
                var orders = controller.ExecuteTurnAndReturnCommands(World.Current);
                var queries = probe.PathQueries;
                var expanded = probe.ExpandedNodes;
                int moves = 0, failed = 0;
                foreach (var order in orders.OfType<Wism.Client.Commands.Command>())
                {
                    if (order is MoveOnceCommand) moves++;
                    if (order.Execute() == ActionState.Failed) failed++;
                }
                var bids = allocator.GetAcceptedBids().Count();
                TestContext.Out.WriteLine($"MEASURE i={i} bids={bids} traces={controller.LastDecisionTraces.Count} moves={moves} failed={failed} plan={queries} total={probe.PathQueries} nodes={expanded} endNodes={probe.ExpandedNodes} x={stack[0].X} y={stack[0].Y}");
                if (condition == "alternate")
                {
                    Assert.That(controller.LastDecisionTraces.Count, Is.EqualTo(2));
                    Assert.That(stack.All(a => a.Tile == map[0,1]), Is.True);
                    return;
                }
                if (condition == "exact")
                {
                    Assert.That(stack.All(a => a.Tile == map[1,1]), Is.True);
                    break;
                }
                if (i < 8) Assert.That(stack.All(a => a.Tile == map[0,2]), Is.True);
                else released = moves;
            }
            if (condition != "exact")
            {
                Assert.That(released, Is.EqualTo(1), "Unblock the route without changing the turn or the stack.");
                Assert.That(stack.All(a => a.Tile == map[1,2]), Is.True);
            }
        }
        finally { Wism.Client.Diagnostics.PerformanceProbe.Current = old; }
    }
}
