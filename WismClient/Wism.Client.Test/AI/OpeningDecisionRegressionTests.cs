using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Wism.Client.AI.Framework;
using Wism.Client.AI.Services;
using Wism.Client.AI.Strategic;
using Wism.Client.AI.Tactical;
using Wism.Client.Commands.Armies;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.AI;

[TestFixture]
[NonParallelizable]
public class OpeningDecisionRegressionTests
{
    [TestCase(true)]
    [TestCase(false)]
    public void LibraryIsNotAnAutonomousDestinationOrSearch(bool atLibrary)
    {
        var map = CreateCorridor();
        var library = MapBuilder.FindLocation("Suzzallo");
        World.Current.AddLocation(library, map[6, 3]);
        var hero = Game.Current.GetCurrentPlayer().HireHero(map[atLibrary ? 6 : 2, 3]);
        hero.MovesRemaining = 12;
        var provider = TestUtilities.CreateControllerProvider();
        var search = new SearchModule(provider.ArmyController, provider.LocationController,
            Game.Current.PathingStrategy, TestUtilities.CreateLogFactory().CreateLogger());
        var stack = new List<Army> { hero };
        var bids = search.GenerateBids(World.Current).ToList();
        var orders = search.GenerateCommands(stack, World.Current).ToList();
        Assert.That(bids, Is.Empty);
        Assert.That(orders, Is.Empty);
        Assert.That(library.Searched, Is.False);
        Assert.That(hero.MovesRemaining, Is.EqualTo(12));
    }

    [Test]
    public void LibrariesDoNotCrowdRewardSitesOutOfTheSearchList()
    {
        var map = CreateCorridor(25);
        for (int x = 3; x <= 18; x++)
        {
            var library = Location.Create(new LocationInfo
            {
                ShortName = $"ReadingRoom{x}", Kind = "Library", Terrain = "Temple"
            });
            World.Current.AddLocation(library, map[x, 3]);
        }
        var ruins = MapBuilder.FindLocation("Stonehenge");
        World.Current.AddLocation(ruins, map[19, 3]);
        var hero = Game.Current.GetCurrentPlayer().HireHero(map[2, 3]);
        hero.MovesRemaining = 12;
        var provider = TestUtilities.CreateControllerProvider();
        var search = new SearchModule(provider.ArmyController, provider.LocationController,
            Game.Current.PathingStrategy, TestUtilities.CreateLogFactory().CreateLogger());
        var bid = search.GenerateBids(World.Current).OfType<StrategicBid>().Single();
        Assert.That(bid.TargetLocationShortName, Is.EqualTo(ruins.ShortName));
    }

    [Test]
    public void LibraryDoesNotReserveTheHeroForAStrategicSearch()
    {
        var map = CreateCorridor();
        var library = MapBuilder.FindLocation("Suzzallo");
        World.Current.AddLocation(library, map[3, 3]);
        var hero = Game.Current.GetCurrentPlayer().HireHero(map[2, 3]);
        var planner = new ClassicStrategicPlanner();
        var plan = planner.Reconcile(World.Current);
        Assert.That(plan.Objectives.Where(o => o.Kind == "Search"), Is.Empty);

        var ruins = MapBuilder.FindLocation("Stonehenge");
        World.Current.AddLocation(ruins, map[8, 3]);
        var objective = planner.Reconcile(World.Current).Objectives.Single(o => o.Kind == "Search");
        Assert.That(objective.TargetLocationShortName, Is.EqualTo(ruins.ShortName));
        Assert.That(objective.AssignedArmyIds, Does.Contain(hero.Id));
    }

    [Test]
    public void HeroWaitsForMovementToContinueSearchInsteadOfReturningToTheRoad()
    {
        var map = CreateCorridor();
        map[6, 3].Terrain = MapBuilder.TerrainKinds["Forest"];
        map[7, 3].Terrain = MapBuilder.TerrainKinds["Forest"];
        var ruins = MapBuilder.FindLocation("Stonehenge");
        World.Current.AddLocation(ruins, map[8, 3]);
        var player = Game.Current.GetCurrentPlayer();
        var hero = player.HireHero(map[5, 3]);
        Game.Current.Players[1].ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), map[1, 3]);
        hero.MovesRemaining = hero.GetEffectiveMovementCost(map[6, 3]) + 1;

        var provider = TestUtilities.CreateControllerProvider();
        var logger = TestUtilities.CreateLogFactory().CreateLogger();
        var pathing = Game.Current.PathingStrategy;
        var search = new SearchModule(provider.ArmyController, provider.LocationController, pathing, logger);
        var pursuit = new ExterminationModule(new PathfindingService(pathing), pathing, provider.ArmyController, logger);
        var controller = new AiController(new SimpleStrategicModule(), new List<ITacticalModule> { search, pursuit });

        foreach (var command in controller.ExecuteTurnAndReturnCommands(World.Current))
        {
            var attempts = 0;
            while (command.Execute() == ActionState.InProgress)
                Assert.That(++attempts, Is.LessThan(12));
        }

        Assert.That(hero.Tile, Is.SameAs(map[6, 3]));
        Assert.That(hero.MovesRemaining, Is.EqualTo(1));
        Assert.That(pursuit.GenerateCommands(new List<Army> { hero }, World.Current).OfType<MoveOnceCommand>(),
            Is.Not.Empty, "The road toward the distant enemy is a legal fallback.");

        for (var decision = 0; decision < 2; decision++)
        {
            Assert.That(controller.ExecuteTurnAndReturnCommands(World.Current), Is.Empty);
            Assert.That(controller.LastDecisionTraces.Single(trace => trace.ModuleName == nameof(SearchModule))
                .BlockingReason, Is.EqualTo(BlockedReasonCategories.InsufficientMoves));
        }

        // The pursuit must be considered again if the search objective disappears.
        ruins.Searched = true;
        Assert.That(controller.ExecuteTurnAndReturnCommands(World.Current).OfType<MoveOnceCommand>(), Is.Not.Empty);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void CapitalKeepsLastDefenderOnlyWhenEnemyCanReachItBeforeNextTurn(bool waterBarrier)
    {
        var map = CreateCorridor();
        var player = Game.Current.GetCurrentPlayer();
        var capital = City.Create(new CityInfo
        {
            ShortName = "TestCapital",
            DisplayName = "Test Capital",
            ProductionInfos = Array.Empty<ProductionInfo>()
        });
        World.Current.AddCity(capital, map[2, 3]);
        player.ClaimCity(capital);
        var defender = player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), map[2, 3]);
        var enemy = Game.Current.Players[1].ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), map[10, 3]);
        enemy.MovesRemaining = 1;
        if (waterBarrier)
        {
            map[7, 3].Terrain = MapBuilder.TerrainKinds["Water"];
        }

        Assert.That(player.Capitol, Is.SameAs(capital));
        Assert.That(capital.MusterArmies(), Is.EqualTo(new[] { defender }));
        var mobile = new GarrisonPolicy().GetMobileArmies(new List<Army> { defender });
        Assert.That(mobile.Count, Is.EqualTo(waterBarrier ? 1 : 0));
    }

    [TestCase(false, 1, true)]
    [TestCase(true, 1, false)]
    [TestCase(false, 12, false)]
    public void DistantPursuitAfterBlockedCapture_RequiresAnAffordableFirstStep(
        bool cheapDiagonal, int available, bool expectedBlocked)
    {
        var map = CreateCorridor();
        var player = Player.Create(Clan.Create(ModFactory.FindClanInfo("LordBane")));
        Game.Current.Players[0] = player;
        player.Turn = 5;
        var enemy = Game.Current.Players[1];
        var infantry = ArmyInfo.GetArmyInfo("LightInfantry");
        var cheap = map[6, 3].Terrain;
        for (var x = 5; x <= 7; x++)
            for (var y = 2; y <= 4; y++)
                map[x, y].Terrain = MapBuilder.TerrainKinds["Hill"];
        if (cheapDiagonal) map[7, 4].Terrain = cheap;
        var city = MapBuilder.FindCity("Marthos");
        World.Current.AddCity(city, map[1, 3]);
        enemy.ClaimCity(city);
        enemy.ConscriptArmy(infantry, map[12, 3]);
        var scout = player.ConscriptArmy(infantry, map[6, 3]);
        scout.MovesRemaining = 1;
        var group = new List<Army> { scout };
        var provider = TestUtilities.CreateControllerProvider();
        var capture = new CaptureModule(provider.ArmyController, provider.CityController,
            TestUtilities.CreateLogFactory().CreateLogger());
        const System.Reflection.BindingFlags flags =
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        using var decision = (IDisposable)typeof(CaptureModule).GetMethod("BeginDecisionPaths", flags)!
            .Invoke(capture, null)!;
        Assert.That(capture.GenerateCommands(group, World.Current).ToList(), Is.Empty);
        var approach = typeof(CaptureModule).GetProperty("PendingTravel", flags)!.GetValue(capture);
        Assert.That(approach, Is.Not.Null);
        scout.MovesRemaining = available;
        var blocks = approach!.GetType().GetMethod("Blocks", flags)!;
        Assert.That(blocks.Invoke(approach, new object[] { map[12, 3], group, Game.Current.PathingStrategy }),
            Is.EqualTo(expectedBlocked));
    }

    [Test]
    public void ExhaustedHillApproach_PreservesCaptureUntilNextTurn()
    {
        var map = CreateCorridor();
        var player = Player.Create(Clan.Create(ModFactory.FindClanInfo("LordBane")));
        Game.Current.Players[0] = player;
        player.Turn = 5;
        var enemy = Game.Current.Players[1];
        var infantry = ArmyInfo.GetArmyInfo("LightInfantry");
        map[6, 3].Terrain = map[5, 3].Terrain = MapBuilder.TerrainKinds["Hill"];
        var city = MapBuilder.FindCity("Marthos");
        World.Current.AddCity(city, map[1, 3]);
        enemy.ClaimCity(city);
        enemy.ConscriptArmy(infantry, map[12, 3]);
        var group = new[] { 4, 1, 1 }.Select(moves =>
        {
            var unit = player.ConscriptArmy(infantry, map[6, 3]);
            unit.MovesRemaining = moves;
            return unit;
        }).ToList();
        var provider = TestUtilities.CreateControllerProvider();
        var logger = TestUtilities.CreateLogFactory().CreateLogger();
        var pathing = Game.Current.PathingStrategy;
        var capture = new CaptureModule(provider.ArmyController, provider.CityController, logger);
        var pursuit = new ExterminationModule(new PathfindingService(pathing), pathing, provider.ArmyController, logger);
        var controller = new AiController(new SimpleStrategicModule(), new List<ITacticalModule> { capture, pursuit });
        Assert.That(pursuit.GenerateCommands(group, World.Current).OfType<MoveOnceCommand>(), Is.Not.Empty);
        for (var decision = 0; decision < 2; decision++)
        {
            var commands = controller.ExecuteTurnAndReturnCommands(World.Current).ToList();
            Assert.That(controller.LastDecisionTraces.Single(t => t.ModuleName == nameof(CaptureModule)).BlockingReason,
                Is.EqualTo(BlockedReasonCategories.InsufficientMoves));
            Assert.That(commands.OfType<MoveOnceCommand>(), Is.Empty, "Do not undo the hill approach for distant pursuit.");
        }

        player.EndTurn();
        Assert.That(player.Turn, Is.EqualTo(6));
        var orders = controller.ExecuteTurnAndReturnCommands(World.Current).ToList();
        var advance = orders.OfType<MoveOnceCommand>().Single();
        Assert.That(advance.X, Is.LessThan(6));
        Assert.That(advance.Armies, Is.EquivalentTo(group));
        foreach (var command in orders)
        {
            var attempts = 0;
            while (command.Execute() == ActionState.InProgress)
                Assert.That(++attempts, Is.LessThan(12));
        }
        Assert.That(group.All(a => a.Tile.X < 6 && a.Tile == group[0].Tile), Is.True);
    }

    [TestCase(false, false, true)]
    [TestCase(true, false, false)]
    [TestCase(false, true, false)]
    public void DistantMarchOnlyWaitsForDeployableRelief(bool onGuard, bool stranded, bool expected)
    {
        var map = CreateCorridor(23);
        var player = Game.Current.Players[0];
        player.Turn = 12;
        var enemy = Game.Current.Players[1];
        var infantry = ArmyInfo.GetArmyInfo("LightInfantry");
        var city = MapBuilder.FindCity("Marthos");
        World.Current.AddCity(city, map[1, 3]);
        enemy.ClaimCity(city);
        enemy.ConscriptArmy(infantry, map[1, 3]).Strength = 6;
        var scout = player.ConscriptArmy(infantry, map[22, 3]);
        scout.Strength = 1;

        var relief = player.ConscriptArmy(infantry, map[6, 3]);
        relief.Strength = 5;
        if (onGuard) relief.Defend();
        if (stranded) map[5, 3].Terrain = MapBuilder.TerrainKinds["Water"];
        var move = new MoveOnceCommand(TestUtilities.CreateControllerProvider().ArmyController,
            new List<Army> { scout }, 3, 3);
        var method = typeof(AiController).GetMethod("IsDistantUnderstrengthAssault",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.That(method!.Invoke(null, new object[] { move }), Is.EqualTo(expected));
    }

    private static Tile[,] CreateCorridor(int width = 13)
    {
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        Game.CreateDefaultGame(TestUtilities.DefaultTestWorld);
        var map = new Tile[width, 7];
        for (var x = 0; x < map.GetLength(0); x++)
        {
            for (var y = 0; y < map.GetLength(1); y++)
            {
                map[x, y] = new Tile { Terrain = MapBuilder.TerrainKinds[y == 3 ? "Road" : "Water"] };
            }
        }

        MapBuilder.AffixMapObjects(map);
        World.CreateWorld(map);
        var player = Game.Current.Players[0];
        player.Capitol = null;
        Game.Current.Players.Clear();
        Game.Current.Players.Add(player);
        Game.Current.Players.Add(Player.Create(Clan.Create(ModFactory.FindClanInfo("Elvallie"))));
        return map;
    }
}
