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
public class DetourBudgetTests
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
    [Test]
    public void SiegeDetourUsesActualStepBudget([Values] bool aStar, [Values] bool pursuit,
        [Values("short", "exact", "smaller", "cleared", "fresh", "alternate", "sealed", "late")] string condition)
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
        if (condition == "sealed") map[2,0].Terrain = MapBuilder.TerrainKinds["Water"];
        var blocker = player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), map[2,2]);
        blocker.MovesRemaining = 0;
        if (condition == "late" || (condition == "sealed" && !pursuit)) blocker.Kill();
        var logger = TestUtilities.CreateLogFactory().CreateLogger();
        ITacticalModule module = pursuit
            ? new ExterminationModule(new PathfindingService(pathing), pathing, cp.ArmyController, logger)
            : new CaptureModule(cp.ArmyController, cp.CityController, GarrisonPolicy.None, logger);
        var bids = module.GenerateBids(World.Current).ToList();
        TestContext.WriteLine("Bids: " + string.Join(",", bids.Select(b => b.Armies.Count)));
        Assert.That(bids.Any(b => b.Armies.Count == 8), Is.True);
        if (condition == "sealed" && !pursuit)
        {
            // Close the last legal corridor after bidding. A fresh planner
            // rejects it up front, while the pending bid must recheck below.
            player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), map[2,2]).MovesRemaining = 0;
            var fresh = new CaptureModule(cp.ArmyController, cp.CityController, GarrisonPolicy.None, logger);
            Assert.That(fresh.GenerateBids(World.Current), Is.Empty);
        }
        if (condition == "short")
        {
            var budgets = stack.Select(a => a.MovesRemaining).ToArray();
            for (int retry = 0; retry < 3; retry++)
            {
                var proposal = module.GenerateCommands(stack, World.Current).ToList();
                TestContext.WriteLine($"Attempt {retry} returned {proposal.Count} orders.");
            }
            Assert.That(stack.Select(a => a.MovesRemaining), Is.EqualTo(budgets));
        }
        if (condition == "fresh" || condition == "alternate" || condition == "cleared" || condition == "smaller")
        {
            // Evaluate the stale approach first, then change just the relevant input.
            var old = module.GenerateCommands(stack, World.Current).ToList();
            TestContext.WriteLine($"Before change: {old.Count} orders");
        }
        if (condition == "fresh")
        {
            var turn = player.Turn;
            typeof(Player).GetMethod("EndTurn", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(player, null);
            Assert.That(player.Turn, Is.EqualTo(turn + 1));
            Assert.That(stack.All(a => a.MovesRemaining == a.Moves), Is.True);
        }
        if (condition == "alternate")
        {
            var nearby = City.Create(new CityInfo { ShortName = "Nearby", DisplayName = "Nearby",
                Income = 20, ProductionInfos = Array.Empty<ProductionInfo>() });
            World.Current.AddCity(nearby, map[0,5]);
            enemy.ClaimCity(nearby);
            enemy.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), nearby.Tile);
            map[0,3].Terrain = MapBuilder.TerrainKinds["Road"];
            module.GenerateBids(World.Current).ToList();
        }
        if (condition == "cleared") blocker.Kill();
        if (condition == "smaller") stack.RemoveAt(0);
        var commands = module.GenerateCommands(stack, World.Current).ToList();
        var reason = ((IBlockedReasonProvider)module).LastBlockingReason;
        var move = commands.OfType<MoveOnceCommand>().SingleOrDefault();
        if (move != null)
        {
            var planned = move.Path[1];
            if (condition == "late")
                player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), map[2,2]);
            cp.ArmyController.SelectArmy(stack);
            var outcome = move.Execute();
            TestContext.WriteLine($"Planned {planned}, first result {outcome}, path {string.Join(" / ",move.Path)}, now {stack[0].Tile}");
        }
        if (condition == "short")
        {
            Assert.That(commands, Is.Empty, "Do not issue an order for an unaffordable detour.");
            Assert.That(reason, Is.EqualTo(BlockedReasonCategories.InsufficientMoves));
            Assert.That(stack.All(a => a.Tile == map[0,2]), Is.True);
        }
        else if (condition == "sealed")
        {
            Assert.That(commands, Is.Empty);
            Assert.That(reason, Is.EqualTo(BlockedReasonCategories.NoRoute));
        }
        else if (condition == "late")
        {
            Assert.That(move, Is.Not.Null);
            Assert.That(move.RouteChecked, Is.True);
            Assert.That(move.Path[1], Is.SameAs(map[1,1]));
            Assert.That(stack.All(a => a.Tile == map[0,2]), Is.True);
        }
        else
        {
            Assert.That(move, Is.Not.Null, reason);
            var expected = condition == "alternate" ? map[0,3] :
                condition == "exact" || condition == "fresh" ? map[1,1] : map[1,2];
            Assert.That(stack.All(a => a.Tile == expected), Is.True);
            if (condition != "fresh") Assert.That(stack.Min(a => a.MovesRemaining), Is.Zero);
        }
    }
}
