using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Wism.Client.AI.Strategic;
using Wism.Client.Commands;
using Wism.Client.Commands.Cities;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.Core.Armies;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.AI;

[TestFixture, NonParallelizable]
public class ThreatenedProductionTests
{
    [TestCase("slow-local", true)]
    [TestCase("remote", false)]
    [TestCase("near-completion", false)]
    [TestCase("barrier", false)]
    [TestCase("distant", false)]
    [TestCase("resident", false)]
    [TestCase("selected-resident", false)]
    [TestCase("no-gold", false)]
    [TestCase("incoming", false)]
    [TestCase("noncapital", false)]
    [TestCase("blocked-incoming", true)]
    public void ReplacesOnlyLateUnsupportedProduction(string condition, bool replace)
    {
        var f = CreateFixture(condition);
        var prior = f.City.Barracks.ArmyInTraining;
        var priorDestination = prior.DestinationCity;
        var priorTurns = prior.TurnsToProduce;
        var gold = f.Player.Gold;
        var module = new ProductionModule(f.Controllers.CityController, TestUtilities.CreateLogFactory().CreateLogger());
        var commands = module.GenerateCommands(World.Current).OfType<StartProductionCommand>()
            .Where(c => c.ProductionCity == f.City).ToList();
        Assert.That(commands.Count, Is.EqualTo(replace ? 1 : 0));
        Assert.That(f.City.Barracks.ArmyInTraining, Is.SameAs(prior), "Planning must not mutate production.");
        Assert.That(f.Player.Gold, Is.EqualTo(gold));
        Assert.That(prior.DestinationCity, Is.SameAs(priorDestination));
        Assert.That(prior.TurnsToProduce, Is.EqualTo(priorTurns));
        if (replace)
        {
            Assert.That(commands[0].ArmyInfo.ShortName, Is.EqualTo("LightInfantry"));
            Assert.That(commands[0].DestinationCity, Is.Null, "The emergency unit must deploy at home.");
            Assert.That(TestUtilities.ExecuteCommandUntilDone(f.Controllers.CommandController, commands[0]),
                Is.EqualTo(ActionState.Succeeded));
            Assert.That(f.City.Barracks.ArmyInTraining.TurnsToProduce, Is.EqualTo(condition=="blocked-incoming" ? 2 : 1));
            Assert.That(new ProductionModule(f.Controllers.CityController, TestUtilities.CreateLogFactory().CreateLogger())
                .GenerateCommands(World.Current).OfType<StartProductionCommand>().Any(c => c.ProductionCity == f.City), Is.False,
                "Replanning must not restart the replacement that is already due next turn.");
        }
    }

    [Test]
    public void IdleCapitalKeepsItsNormalProductionChoice()
    {
        var f = CreateFixture("slow-local");
        f.City.Barracks.StopProduction();
        f.Player.ConscriptArmy(ArmyInfo.GetArmyInfo("HeavyInfantry"),World.Current.Map[10,3]);
        var command = new ProductionModule(f.Controllers.CityController, TestUtilities.CreateLogFactory().CreateLogger())
            .GenerateCommands(World.Current).OfType<StartProductionCommand>().Single(c => c.ProductionCity==f.City);
        Assert.That(command.ArmyInfo.ShortName, Is.EqualTo("Cavalry"), "An opening build is not an overdue replacement.");
    }

    [Test]
    public void FailedReplacementPreservesPaidProjectAndQueuedDelivery()
    {
        var f = CreateFixture("slow-local");
        var project = f.City.Barracks.ArmyInTraining;
        var queued = new ArmyInTraining { ArmyInfo=ArmyInfo.GetArmyInfo("LightInfantry"),
            ProductionCity=f.City, DestinationCity=f.Player.GetCities().First(c => c != f.City), TurnsToDeliver=2 };
        f.City.Barracks.ArmiesToDeliver = new Queue<ArmyInTraining>(new[] { queued });
        var command = new ProductionModule(f.Controllers.CityController, TestUtilities.CreateLogFactory().CreateLogger())
            .GenerateCommands(World.Current).OfType<StartProductionCommand>().Single(c => c.ProductionCity == f.City);
        f.Player.Gold = 0; // Earlier queued commands may have spent the available gold.
        Assert.That(TestUtilities.ExecuteCommandUntilDone(f.Controllers.CommandController, command), Is.EqualTo(ActionState.Failed));
        Assert.That(f.City.Barracks.ArmyInTraining, Is.SameAs(project));
        Assert.That(f.City.Barracks.ArmiesToDeliver.Single(), Is.SameAs(queued));
        Assert.That(queued.TurnsToDeliver, Is.EqualTo(2));
    }

    [Test]
    public void ReplacementActuallyDeploysBeforeSecondEnemyTurn()
    {
        var f = CreateFixture("slow-local");
        var cp = f.Controllers;
        var commands = new ProductionModule(cp.CityController, TestUtilities.CreateLogFactory().CreateLogger())
            .GenerateCommands(World.Current).OfType<StartProductionCommand>()
            .Where(c => c.ProductionCity == f.City).ToList();
        foreach (var command in commands)
            Assert.That(TestUtilities.ExecuteCommandUntilDone(cp.CommandController, command), Is.EqualTo(ActionState.Succeeded));
        Assert.That(TestUtilities.EndTurn(cp.CommandController, cp.GameController), Is.EqualTo(ActionState.Succeeded));
        Assert.That(TestUtilities.StartTurn(cp), Is.EqualTo(ActionState.Succeeded));
        var attackers = new List<Army> { f.Enemy };
        Assert.That(TestUtilities.Select(cp, attackers), Is.EqualTo(ActionState.Succeeded));
        for (var x = 12; x >= 5; x--)
            Assert.That(TestUtilities.MoveUntilDone(cp.CommandController, cp.ArmyController, attackers, x, 3),
                Is.EqualTo(ActionState.Succeeded));
        Assert.That(f.Enemy.MovesRemaining, Is.Zero);
        Assert.That(TestUtilities.EndTurn(cp.CommandController, cp.GameController), Is.EqualTo(ActionState.Succeeded));
        Assert.That(TestUtilities.StartTurn(cp), Is.EqualTo(ActionState.Succeeded));
        Assert.That(Game.Current.GetCurrentPlayer(), Is.SameAs(f.Player));
        var defenders = f.City.GetTiles().SelectMany(t => t.GetAllArmies()).Where(a => a.Player == f.Player).ToList();
        Assert.That(defenders.Count, Is.EqualTo(1), "Show a delivered defender, not just an intent to build one.");
        Assert.That(defenders[0].Strength, Is.EqualTo(3));
    }

    private static (ControllerProvider Controllers, Player Player, City City, Army Enemy) CreateFixture(string condition)
    {
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        var cp = TestUtilities.CreateControllerProvider();
        Assert.That(TestUtilities.NewGame(cp, TestUtilities.DefaultTestWorld), Is.EqualTo(ActionState.Succeeded));
        Assert.That(TestUtilities.StartTurn(cp), Is.EqualTo(ActionState.Succeeded));
        var player = Game.Current.GetCurrentPlayer();
        player.IsHuman = false;
        var map = new Tile[29, 7];
        for (var x = 0; x < 29; x++)
            for (var y = 0; y < 7; y++)
                map[x, y] = new Tile { Terrain = MapBuilder.TerrainKinds[y == 3 ? "Road" : "Water"] };
        MapBuilder.AffixMapObjects(map);
        World.CreateWorld(map);
        player.Capitol = null;
        Game.Current.Players.Clear();
        Game.Current.Players.Add(player);
        var enemyPlayer = Player.Create(Clan.Create(ModFactory.FindClanInfo("Elvallie")));
        Game.Current.Players.Add(enemyPlayer);
        var roster = new[] {
            new ProductionInfo { ArmyInfoName="LightInfantry", Strength=3, Moves=10, TurnsToProduce=condition=="blocked-incoming" ? 2 : 1, Upkeep=4 },
            new ProductionInfo { ArmyInfoName="Cavalry", Strength=6, Moves=16, TurnsToProduce=4, Upkeep=8 } };
        var city = AddCity("ReplacementCity", map[2,3], roster);player.ClaimCity(city);
        var rear = AddCity("RearCity", map[26,3], Array.Empty<ProductionInfo>());player.ClaimCity(rear);
        enemyPlayer.ClaimCity(AddCity("EnemyHome", map[25,6], Array.Empty<ProductionInfo>()));
        if (condition=="noncapital") player.Capitol=rear;
        player.Gold = 100;
        Assert.That(city.Barracks.StartProduction(ArmyInfo.GetArmyInfo("Cavalry"), condition=="remote" ? rear : null), Is.True);
        city.Barracks.ArmyInTraining.TurnsToProduce = condition=="near-completion" ? 1 : condition=="blocked-incoming" ? 3 : 2;
        var enemy = enemyPlayer.ConscriptArmy(ArmyInfo.GetArmyInfo("HeavyInfantry"), map[condition=="distant" ? 22 : 13,3]);
        enemy.Moves = enemy.MovesRemaining = 8;
        if (condition=="barrier") map[7,3].Terrain=MapBuilder.TerrainKinds["Water"];
        if (condition=="no-gold") player.Gold=0;
        if (condition=="resident" || condition=="selected-resident")
        {
            var resident=player.ConscriptArmy(ArmyInfo.GetArmyInfo("HeavyInfantry"), city.Tile);
            if (condition=="selected-resident") Assert.That(TestUtilities.Select(cp,new List<Army>{resident}), Is.EqualTo(ActionState.Succeeded));
        }
        if (condition=="incoming") rear.Barracks.ArmiesToDeliver = new Queue<ArmyInTraining>(new[] {
            new ArmyInTraining { ArmyInfo=ArmyInfo.GetArmyInfo("LightInfantry"), ProductionCity=rear, DestinationCity=city, TurnsToDeliver=1 } });
        if (condition=="blocked-incoming")
        {
            map[25,3].Terrain = map[28,3].Terrain = MapBuilder.TerrainKinds["Water"];
            foreach (var tile in rear.GetTiles())
                for (var i=0;i<Army.MaxArmies;i++) player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"),tile);
            rear.Barracks.ArmiesToDeliver = new Queue<ArmyInTraining>(new[] {
                new ArmyInTraining { ArmyInfo=ArmyInfo.GetArmyInfo("LightInfantry"), ProductionCity=rear, DestinationCity=rear, TurnsToDeliver=0 },
                new ArmyInTraining { ArmyInfo=ArmyInfo.GetArmyInfo("LightInfantry"), ProductionCity=rear, DestinationCity=city, TurnsToDeliver=1 } });
            Assert.That(new Wism.Client.Core.Armies.DeploymentStrategies.DefaultDeploymentStrategy()
                .TryFindNextOpenTile(player, ArmyInfo.GetArmyInfo("LightInfantry"),rear.Tile,out _), Is.False);
        }
        return (cp,player,city,enemy);
    }

    [TestCase("local", true)]
    [TestCase("unoccupied", false)]
    [TestCase("channel", false)]
    [TestCase("distant", false)]
    [TestCase("duel", false)]
    public void ForwardOnlyWhenLocalDeploymentDoesNotServeTheFront(string scenario, bool local)
    {
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        var cp = TestUtilities.CreateControllerProvider();
        Assert.That(TestUtilities.NewGame(cp, TestUtilities.DefaultTestWorld), Is.EqualTo(ActionState.Succeeded));
        Assert.That(TestUtilities.StartTurn(cp), Is.EqualTo(ActionState.Succeeded));
        var player = Game.Current.GetCurrentPlayer();
        player.IsHuman = false;
        var map = new Tile[29, 7];
        for (int x = 0; x < 29; x++)
            for (int y = 0; y < 7; y++)
                map[x,y] = new Tile { Terrain = MapBuilder.TerrainKinds[scenario == "channel" && x == 6 ? "Water" : "Road"] };
        MapBuilder.AffixMapObjects(map);
        World.CreateWorld(map);
        player.Capitol = null;
        Game.Current.Players.Clear();
        Game.Current.Players.Add(player);
        var enemy = Player.Create(Clan.Create(ModFactory.FindClanInfo("Elvallie")));
        Game.Current.Players.Add(enemy);
        var origin = AddCity("Origin", map[2,3], new[] { new ProductionInfo {
            ArmyInfoName = "Cavalry", Strength = 6, Moves = 16, TurnsToProduce = 2, Upkeep = 8 } });
        var receiver = AddCity("Receiver", map[10,3], Array.Empty<ProductionInfo>());
        player.ClaimCity(origin);
        player.ClaimCity(receiver);
        enemy.ClaimCity(AddCity("Opponent", map[scenario == "distant" ? 22 : 15,3], Array.Empty<ProductionInfo>()));
        if (scenario != "duel")
        {
            var third = Player.Create(Clan.Create(ModFactory.FindClanInfo("LordBane")));
            Game.Current.Players.Add(third);
            third.ClaimCity(AddCity("OtherFront", map[26,3], Array.Empty<ProductionInfo>()));
        }
        player.Gold = 100;
        var infantry = ArmyInfo.GetArmyInfo("LightInfantry");
        player.ConscriptArmy(infantry, origin.Tile);
        if (scenario != "unoccupied")
            player.ConscriptArmy(infantry, receiver.Tile);
        var command = new ProductionModule(cp.CityController, TestUtilities.CreateLogFactory().CreateLogger())
            .GenerateCommands(World.Current).OfType<StartProductionCommand>().Single(c => c.ProductionCity == origin);
        Assert.That(command.DestinationCity, Is.SameAs(local ? null : receiver));
        Assert.That(TestUtilities.ExecuteCommandUntilDone(cp.CommandController, command), Is.EqualTo(ActionState.Succeeded));
        Assert.That(origin.Barracks.ArmyInTraining.DestinationCity, Is.SameAs(local ? null : receiver));
    }

    private static City AddCity(string name, Tile tile, ProductionInfo[] production)
    {
        var city=City.Create(new CityInfo { ShortName=name,DisplayName=name,Income=20,ProductionInfos=production });
        World.Current.AddCity(city,tile);return city;
    }
}
