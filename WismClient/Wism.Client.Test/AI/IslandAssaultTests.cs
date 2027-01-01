using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Wism.Agent.Playground;
using Wism.Client.AI.Framework;
using Wism.Client.Commands;
using Wism.Client.Commands.Armies;
using Wism.Client.Commands.Cities;
using Wism.Client.Commands.Players;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.Core.Armies;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.AI;

[TestFixture]
public sealed class IslandAssaultTests
{
    private ControllerProvider controllers;
    private Player player;
    private Tile[,] map;
    private AiController ai;

    [SetUp]
    public void SetUp()
    {
        controllers = TestUtilities.CreateControllerProvider();
        TestUtilities.NewGame(controllers, TestUtilities.DefaultTestWorld);
        TestUtilities.StartTurn(controllers);
        player = Game.Current.GetCurrentPlayer();
        player.IsHuman = false;
        map = World.Current.Map;
        var secondCity = map[5, 7].City;
        foreach (var guard in secondCity.MusterArmies()) guard.Kill();
        player.ClaimCity(secondCity);
        for (int y = 0; y < map.GetLength(1); y++)
            map[6, y].Terrain = Terrain.Create(ModFactory.FindTerrainInfo("Water"));
        player.Capitol.Barracks = new Barracks(player.Capitol, new[] {
            new ProductionInfo { ArmyInfoName = "LightInfantry", Upkeep = 4, Strength = 3, Moves = 10, TurnsToProduce = 1 },
            new ProductionInfo { ArmyInfoName = "Griffins", Upkeep = 16, Strength = 5, Moves = 16, TurnsToProduce = 5 }
        });
        ai = WarlordsClassicAiFactory.CreateController(controllers, TestUtilities.CreateLogFactory().CreateLogger());
    }

    private List<ICommandAction> Next() => ai.ExecuteTurnAndReturnCommands(World.Current);

    [Test]
    public void ProfileCheckpoint_LabelsFreshIslandDecisionAsProductionReviewOnly()
    {
        var commands = Next().Cast<Command>().ToArray();
        Assert.That(commands.Single(), Is.TypeOf<ReviewProductionCommand>());
        Assert.That(PlaygroundScenarioRunner.DescribeCheckpointDecision(commands), Is.EqualTo("production-review-only"));
    }

    [TestCase(0)]
    [TestCase(164)]
    public void NoSpareIncome_ReleasesOnlyOrdinaryMainlandFieldArmies(int gold)
    {
        var infantry = ArmyInfo.GetArmyInfo("LightInfantry");
        var reserve = player.ConscriptArmy(infantry, map[1, 3]);
        var guard = player.ConscriptArmy(infantry, player.Capitol.Tile);
        var sentry = player.ConscriptArmy(infantry, map[1, 4]);
        sentry.Defend();
        var landing = player.ConscriptArmy(infantry, map[10, 5]);
        player.Gold = gold;
        reserve.Upkeep = player.GetIncome();
        Assert.That(Next().Single(), Is.TypeOf<ReviewProductionCommand>());
        var order = Next().OfType<DisbandArmiesCommand>().Single();
        Assert.That(order.Armies, Is.EquivalentTo(new[] { reserve }));
        Assert.That(order.Execute(), Is.EqualTo(ActionState.Succeeded));
        Assert.That(player.GetArmies(), Is.SupersetOf(new[] { guard, sentry, landing }));
        Assert.That(Next().OfType<DisbandArmiesCommand>(), Is.Empty);
    }

    [Test]
    public void Funded_IslandTarget_OrdersFlightInsteadOfInfantry()
    {
        player.Gold = 100;
        Next();
        var orders = Next().OfType<StartProductionCommand>().ToList();
        Assert.That(orders, Is.Not.Empty);
        Assert.That(orders.All(o => o.ArmyInfo.CanFly), Is.True);
        Assert.That(orders.First().Execute(), Is.EqualTo(ActionState.Succeeded));
    }

    [Test]
    public void MixedStack_OnlyFlyersLeaveForIsland()
    {
        player.Gold = 0;
        var flyer = player.ConscriptArmy(ArmyInfo.GetArmyInfo("Griffins"), map[1, 3]);
        var infantry = player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), flyer.Tile);
        infantry.Defend();
        Next();
        var order = Next().OfType<SelectArmyCommand>().Single();
        Assert.That(order.Armies, Is.EquivalentTo(new[] { flyer }));
    }

    [Test]
    public void EnemyOnMainland_RemainsWithOrdinaryPlanner()
    {
        var opponent = Game.Current.Players.Single(p => p != player);
        opponent.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), map[1, 3]);
        Assert.That(Next().OfType<RenewProductionCommand>(), Is.Not.Empty);
    }

    [TestCase("Bridge")]
    [TestCase("Grass")]
    public void ConnectedTarget_RemainsWithOrdinaryPlanner(string terrain)
    {
        for (int x = 4; x <= 6; x++)
            map[x, 4].Terrain = Terrain.Create(ModFactory.FindTerrainInfo(x == 6 ? terrain : "Grass"));
        Assert.That(Next().OfType<RenewProductionCommand>(), Is.Not.Empty);
    }
}
