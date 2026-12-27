using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Wism.Client.AI.Framework;
using Wism.Client.AI.Services;
using Wism.Client.Commands;
using Wism.Client.Commands.Players;
using Wism.Client.Core;
using Wism.Client.Controllers;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;
using Wism.Client.Pathing;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.AI;

[TestFixture, NonParallelizable]
public class CityGarrisonLifecycleTests
{
    [TestCase(1, 2, 0)]
    [TestCase(12, 4, 1)]
    [TestCase(35, 8, 2)]
    [TestCase(25, 4, 1)]
    [TestCase(30, 6, 2)]
    [TestCase(100, 2, 1)]
    [TestCase(8, 3, 0)]
    [TestCase(8, 4, 0)]
    [TestCase(8, 8, 0)]
    [TestCase(9, 3, 1)]
    [TestCase(30, 5, 1)]
    public void PeacefulCityReserveFollowsEmpireLifecycle(int turn, int cities, int expectedReserve)
    {
        var f = CreateFixture(turn, cities);
        var policy = new GarrisonPolicy();
        var mobile = policy.GetMobileArmies(f.Residents);
        Assert.That(f.Residents.Count - mobile.Count, Is.EqualTo(expectedReserve));
        Assert.That(f.Residents.SelectMany(a => policy.GetMobileArmies(new List<Army> { a })),
            Is.EquivalentTo(mobile), "Subset queries must preserve the same city-wide reserve.");
        Assert.That(mobile, Does.Contain(f.Fast), "Keep the fast field unit available when ordinary defenders exist.");
    }

    [Test]
    public void PoorLateEmpireKeepsLightReserveAndReleasesFieldForce()
    {
        var f = CreateFixture(35, 8);
        f.Player.Gold = 0;
        foreach (var city in f.Player.GetCities()) city.Info.Income = 0;
        var mobile = new GarrisonPolicy().GetMobileArmies(f.Residents);
        Assert.That(f.Residents.Count - mobile.Count, Is.EqualTo(1));
        Assert.That(mobile.Count, Is.GreaterThan(0));
    }

    [Test]
    public void RoutineGarrisonsCannotConsumeMoreThanHalfTheOrdinaryArmy()
    {
        var f = CreateFixture(35, 8);
        var cities = f.Player.GetCities().Take(4).ToArray();
        for (var i = 0; i < f.Residents.Count; i++)
        {
            var army = f.Residents[i];
            army.Tile.RemoveArmies(new List<Army> { army });
            cities[i].Tile.AddArmy(army);
        }
        var policy = new GarrisonPolicy();
        var mobile = f.Residents.SelectMany(a => policy.GetMobileArmies(new List<Army> { a })).ToArray();
        Assert.That(mobile.Length, Is.GreaterThanOrEqualTo(2), "An understrength empire still needs a field force.");
        Assert.That(mobile.Length, Is.LessThan(4), "Resource limits must not erase every routine garrison.");
    }

    [Test]
    public void DistantWizardOverridesOpeningReleaseUsingRenewedMovement()
    {
        var f = CreateFixture(1, 2);
        var wizard = f.Enemy.ConscriptArmy(ArmyInfo.GetArmyInfo("Wizards"), World.Current.Map[42, 3]);
        wizard.MovesRemaining = 0;
        Assert.That(wizard.Moves, Is.EqualTo(50));
        var policy = new GarrisonPolicy();
        Assert.That(policy.CanEnemyReachCity(f.City, f.Player, 1), Is.True);
        Assert.That(policy.GetMobileArmies(f.Residents).Count, Is.LessThan(f.Residents.Count));
        Assert.That(wizard.Tile, Is.SameAs(World.Current.Map[42, 3]));
        Assert.That(wizard.MovesRemaining, Is.Zero, "Threat observation must not move or renew the enemy.");
    }

    [Test]
    public void RoutineReservedStackNeedsNoThreatRouteQuery()
    {
        var f = CreateFixture(12, 4);
        f.Enemy.ConscriptArmy(ArmyInfo.GetArmyInfo("Wizards"), World.Current.Map[42, 3]);
        var policy = new GarrisonPolicy();
        var pathing = new CountingPathing(Game.Current.PathingStrategy);
        Game.Current.PathingStrategy = pathing;
        Assert.That(policy.CanEnemyReachCity(f.City, f.Player, 1), Is.True);
        Assert.That(pathing.Calls, Is.GreaterThan(0), "The enemy must exercise actual legal pathing.");
        pathing.Calls = 0;
        var reserved = f.Residents.Where(a => a != f.Fast).OrderByDescending(a => a.Id).First();
        using (policy.BeginDecision())
            Assert.That(policy.GetMobileArmies(new List<Army> { reserved }), Is.Empty);
        Assert.That(pathing.Calls, Is.Zero,
            "Threat evaluation cannot release an army already committed to routine defense.");

        using (policy.BeginDecision())
            Assert.That(policy.GetMobileArmies(new List<Army> { f.Fast }), Does.Contain(f.Fast),
                "The emergency reserve must leave this spare cavalry mobile.");
        Assert.That(pathing.Calls, Is.GreaterThan(0),
            "A mobile remainder must still evaluate the fast enemy on a fresh decision.");
    }

    [Test]
    public void EmptyEstablishedCityStartsLocalDefenderInsteadOfAnotherForwardVector()
    {
        var f = CreateProductionFixture();
        var module = new Wism.Client.AI.Strategic.ProductionModule(f.Controllers.CityController,
            TestUtilities.CreateLogFactory().CreateLogger());
        var start = module.GenerateCommands(World.Current).OfType<Wism.Client.Commands.Cities.StartProductionCommand>()
            .Single(command => command.ProductionCity == f.City);
        Assert.That(start.DestinationCity, Is.Null);
        Assert.That(start.ArmyInfo.ShortName, Is.EqualTo("LightInfantry"));
        Assert.That(start.Execute(), Is.EqualTo(ActionState.Succeeded));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void EstablishedGarrisonFillPreservesAlreadyPaidProject(bool forward)
    {
        var f = CreateProductionFixture();
        Assert.That(f.City.Barracks.StartProduction(ArmyInfo.GetArmyInfo("Cavalry"),
            forward ? f.Player.Capitol : null), Is.True);
        var paid = f.City.Barracks.ArmyInTraining;
        var gold = f.Player.Gold;
        var module = new Wism.Client.AI.Strategic.ProductionModule(f.Controllers.CityController,
            TestUtilities.CreateLogFactory().CreateLogger());
        Assert.That(module.GenerateCommands(World.Current).OfType<Wism.Client.Commands.Cities.StartProductionCommand>()
            .Any(command => command.ProductionCity == f.City), Is.False);
        Assert.That(f.City.Barracks.ArmyInTraining, Is.SameAs(paid));
        Assert.That(f.Player.Gold, Is.EqualTo(gold));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void ReturningHeroCoversThreatenedHomeButNotOrdinaryConquest(bool originalHome)
    {
        var f = CreateProductionFixture();
        f.City.Info.ClanName = originalHome ? f.Player.Clan.ShortName : "Neutral";
        var hero = f.Player.HireHero(f.City.Tile);
        var policy = new GarrisonPolicy();
        var group = new List<Army> { hero };
        Assert.That(f.City, Is.Not.SameAs(f.Player.Capitol));
        Assert.That(policy.GetMobileArmies(group), Does.Contain(hero));
        AddApproachingForce(f, policy);
        Assert.That(policy.GetMobileArmies(group).Contains(hero), Is.EqualTo(!originalHome));
    }

    [Test]
    public void CapitalReleasesFastExpeditionAndThenHandsWatchToInfantry()
    {
        var f = CreateProductionFixture();
        f.Player.Capitol = f.City;
        typeof(Player).GetProperty(nameof(Player.Turn)).SetValue(f.Player, 5);
        var hero = f.Player.HireHero(f.City.Tile);
        var cavalry = f.Player.ConscriptArmy(ArmyInfo.GetArmyInfo("Cavalry"),
            f.City.GetTiles().First(t => t != hero.Tile));
        typeof(Army).GetProperty(nameof(Army.Moves)).SetValue(cavalry, 20);
        var policy = new GarrisonPolicy();
        AddApproachingForce(f, policy);
        Assert.That(policy.GetMobileArmies(new List<Army> { cavalry }), Does.Contain(cavalry));
        Assert.That(policy.GetMobileArmies(new List<Army> { hero }), Is.Empty);
        var module = new Wism.Client.AI.Strategic.ProductionModule(f.Controllers.CityController,
            TestUtilities.CreateLogFactory().CreateLogger());
        var order = module.GenerateCommands(World.Current).OfType<Wism.Client.Commands.Cities.StartProductionCommand>()
            .Single(c => c.ProductionCity == f.City);
        Assert.That(order.DestinationCity, Is.Null);
        Assert.That(order.ArmyInfo.ShortName, Is.EqualTo("LightInfantry"));
        cavalry.Tile.RemoveArmies(new List<Army> { cavalry });
        World.Current.Map[55, 3].AddArmy(cavalry);
        var relief = f.Player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), f.City.Tile);
        Assert.That(policy.GetMobileArmies(new List<Army> { hero }), Does.Contain(hero));
        Assert.That(policy.GetMobileArmies(new List<Army> { relief }), Is.Empty);
    }

    [TestCase("safe")]
    [TestCase("home")]
    [TestCase("incoming")]
    [TestCase("paid")]
    [TestCase("fresh")]
    [TestCase("distant")]
    public void OutpostDepartureRequiresNearbyNeutralAndLocalRelief(string scenario)
    {
        var f = CreateFixture(10, 4, production: true);
        foreach (var unit in f.Residents.Where(unit => unit != f.Fast))
        {
            unit.Tile.RemoveArmies(new List<Army> { unit });
            World.Current.Map[55, 3].AddArmy(unit);
        }
        f.Fast.MovesRemaining = scenario == "fresh" ? f.Fast.Moves : scenario == "distant" ? 1 : 7;
        var policy = new GarrisonPolicy();
        if (scenario == "home") f.Player.Capitol = f.City;
        if (scenario == "incoming") AddApproachingForce(f, policy);
        if (scenario == "paid")
            Assert.That(f.City.Barracks.StartProduction(ArmyInfo.GetArmyInfo("Cavalry"), f.Player.Capitol), Is.True);
        var capture = new CaptureModule(f.Controllers.ArmyController, f.Controllers.CityController, policy,
            TestUtilities.CreateLogFactory().CreateLogger());
        Assert.That(policy.GetMobileArmies(new List<Army> { f.Fast }), Is.Empty);
        var bids = capture.GenerateBids(World.Current).Where(b => b.Armies.Contains(f.Fast)).ToList();
        if (scenario != "safe")
        {
            Assert.That(bids, Is.Empty);
            return;
        }

        var order = capture.GenerateCommands(bids.Single().Armies, World.Current).Single()
            as Wism.Client.Commands.Cities.StartProductionCommand;
        Assert.That(order, Is.Not.Null);
        Assert.That(order.ProductionCity, Is.SameAs(f.City));
        Assert.That(order.DestinationCity, Is.Null);
        Assert.That(order.ArmyInfo.ShortName, Is.EqualTo("LightInfantry"));
        Assert.That(order.Execute(), Is.EqualTo(ActionState.Succeeded));
        var next = capture.GenerateBids(World.Current).Single(b => b.Armies.Contains(f.Fast));
        Assert.That(capture.GenerateCommands(next.Armies, World.Current).Any(c => c.GetType().Name.Contains("Move")), Is.True);
    }


    private static void AddApproachingForce(Fixture f, GarrisonPolicy policy)
    {
        var enemy = f.Enemy.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), World.Current.Map[19, 3]);
        typeof(Army).GetProperty(nameof(Army.Moves)).SetValue(enemy, 10);
        Assert.That(policy.CanEnemyReachCity(f.City, f.Player, 1), Is.False);
        Assert.That(policy.CanEnemyReachCity(f.City, f.Player, 2), Is.True);
    }

    private static Fixture CreateProductionFixture()
    {
        var f = CreateFixture(12, 4, production: true);
        f.Player.ClaimCity(f.Opportunity);
        foreach (var army in f.Residents)
        {
            army.Tile.RemoveArmies(new List<Army> { army });
            World.Current.Map[55, 3].AddArmy(army);
        }
        return f;
    }

    [Test]
    public void CompleteNativeStyleTurnRetainsMidgameGarrisonAndAllowsExpansion()
    {
        // This locks repeated provider batches and complete-turn behavior. It
        // does not qualify Unity command processors or native presentation.
        var f = CreateFixture(12, 4);
        var provider = WarlordsClassicAiFactory.CreateCommandProvider(f.Controllers,
            TestUtilities.CreateLogFactory().CreateLogger());
        var ended = false;
        var entryTurn = f.Player.Turn;
        for (var batch = 0; batch < 100 && !ended; batch++)
        {
            provider.GenerateCommands();
            var commands = provider.GetBufferedCommands().Cast<Command>().ToArray();
            Assert.That(commands, Is.Not.Empty);
            foreach (var command in commands)
            {
                var result = command.Execute();
                for (var phase = 0; phase < 1000 && result == ActionState.InProgress; phase++)
                    result = command.Execute();
                Assert.That(result, Is.Not.EqualTo(ActionState.InProgress), command.ToString());
                if (command is EndTurnCommand)
                {
                    Assert.That(result, Is.EqualTo(ActionState.Succeeded));
                    ended = true;
                    break;
                }
            }
        }
        Assert.That(ended, Is.True, "A decision batch is not a completed turn.");
        Assert.That(f.Player.Turn, Is.EqualTo(entryTurn + 1));
        Assert.That(f.City.GetTiles().SelectMany(t => t.GetAllArmies()).Count(a => a.Player == f.Player),
            Is.GreaterThanOrEqualTo(1), "Later decision batches must not march the reserve away.");
        Assert.That(f.Opportunity.Clan, Is.EqualTo(f.Player.Clan), "Light defense must still allow the nearby capture.");
    }

    private static Fixture CreateFixture(int turn, int cityCount, bool production = false)
    {
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        var cp = TestUtilities.CreateControllerProvider();
        Assert.That(TestUtilities.NewGame(cp, TestUtilities.DefaultTestWorld), Is.EqualTo(ActionState.Succeeded));
        Assert.That(TestUtilities.StartTurn(cp), Is.EqualTo(ActionState.Succeeded));
        var player = Player.Create(Clan.Create(ModFactory.FindClanInfo("Sirians")));
        var enemy = Player.Create(Clan.Create(ModFactory.FindClanInfo("LordBane")));
        Game.Current.Players.Clear();
        Game.Current.Players.Add(player);
        Game.Current.Players.Add(enemy);
        var map = new Tile[120, 12];
        for (var x = 0; x < 120; x++)
            for (var y = 0; y < 12; y++)
                map[x, y] = new Tile { Terrain = MapBuilder.TerrainKinds["Road"] };
        MapBuilder.AffixMapObjects(map);
        World.CreateWorld(map);
        player.Capitol = null;
        enemy.Capitol = null;
        var home = AddCity("Home", map[2, 8]);
        player.ClaimCity(home);
        var city = AddCity("Garrison", map[3, 3], production ? new[]
        {
            new ProductionInfo { ArmyInfoName = "LightInfantry", Strength = 2, Moves = 8, TurnsToProduce = 1, Upkeep = 4 },
            new ProductionInfo { ArmyInfoName = "Cavalry", Strength = 5, Moves = 16, TurnsToProduce = 4, Upkeep = 4 }
        } : null);
        player.ClaimCity(city);
        for (var i = 2; i < cityCount; i++) player.ClaimCity(AddCity("Owned" + i, map[8 + i * 4, 8]));
        enemy.ClaimCity(AddCity("EnemyHome", map[110, 8]));
        var opportunity = AddCity("Opportunity", map[8, 3]);
        typeof(Player).GetProperty(nameof(Player.Turn)).SetValue(player, turn);
        player.IsHuman = false;
        player.Gold = 1000;
        var residents = Enumerable.Range(0, 3).Select(_ =>
            player.ConscriptArmy(ArmyInfo.GetArmyInfo("HeavyInfantry"), city.Tile)).ToList();
        var fast = player.ConscriptArmy(ArmyInfo.GetArmyInfo("Cavalry"), city.Tile);
        residents.Add(fast);
        return new Fixture(cp, player, enemy, city, opportunity, residents, fast);
    }

    private static City AddCity(string name, Tile tile, ProductionInfo[] production = null)
    {
        var city = City.Create(new CityInfo
        {
            ShortName = name, DisplayName = name, Income = 20,
            ProductionInfos = production ?? Array.Empty<ProductionInfo>()
        });
        World.Current.AddCity(city, tile);
        return city;
    }

    private sealed record Fixture(ControllerProvider Controllers, Player Player, Player Enemy,
        City City, City Opportunity, List<Army> Residents, Army Fast);

    private sealed class CountingPathing : IConstrainedPathingStrategy
    {
        private readonly IPathingStrategy inner;
        public int Calls;
        public CountingPathing(IPathingStrategy inner) { this.inner = inner; }
        public void FindShortestRoute(Tile[,] map, List<Army> armies, Tile target,
            out IList<Tile> route, out float distance, bool ignoreClan = false)
        {
            this.Calls++;
            this.inner.FindShortestRoute(map, armies, target, out route, out distance, ignoreClan);
        }
        public void FindShortestRoute(Tile[,] map, List<Army> armies, Tile target,
            out IList<Tile> route, out float distance, bool ignoreClan, Predicate<Tile> admitTile)
        {
            this.Calls++;
            if (this.inner is IConstrainedPathingStrategy constrained)
                constrained.FindShortestRoute(map, armies, target, out route, out distance, ignoreClan, admitTile);
            else this.inner.FindShortestRoute(map, armies, target, out route, out distance, ignoreClan);
        }
    }
}
