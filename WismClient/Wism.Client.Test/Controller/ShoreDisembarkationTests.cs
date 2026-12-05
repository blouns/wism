using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;
using Wism.Client.Pathing;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.Controller;

[TestFixture]
public class ShoreDisembarkationTests
{
    [SetUp]
    public void Setup()
    {
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        Game.CreateDefaultGame("TestWorld");
    }

    [TestCase(false, false, 1)]
    [TestCase(false, true, 1)]
    [TestCase(true, false, 1)]
    [TestCase(true, true, 1)]
    [TestCase(true, false, 7)]
    public void PassengerCanLandAfterTransport(bool navyLeaves, bool diagonal, int count)
    {
        var f = Transport(navyLeaves, count, count == 7 ? "Undead" : "LightInfantry");
        var destination = World.Current.Map[diagonal ? 3 : 2, 2];
        destination.Terrain = MapBuilder.TerrainKinds["Road"];
        var remaining = f.Passenger.MovesRemaining;
        var navyRemaining = f.Navy.MovesRemaining;
        var navyTile = f.Navy.Tile;
        var movers = f.Passengers;
        var budgets = movers.ToDictionary(army => army.Id, army => army.MovesRemaining);
        var controllers = TestUtilities.CreateControllerProvider();
        TestUtilities.Select(controllers, movers);
        IList<Tile> path = null;

        Assert.That(controllers.ArmyController.MoveOneStep(movers, destination, ref path, out _),
            Is.EqualTo(ActionState.InProgress), "An occupied coastal source must not prevent landing.");
        Assert.That(f.Passenger.Tile, Is.SameAs(destination));
        Assert.That(f.Passenger.MovesRemaining, Is.EqualTo(remaining - f.Passenger.GetEffectiveMovementCost(destination)));
        Assert.That(movers.All(army => army.Tile == destination &&
            army.MovesRemaining == budgets[army.Id] - army.GetEffectiveMovementCost(destination)), Is.True);
        Assert.That(f.Navy.Tile, Is.SameAs(navyTile));
        Assert.That(f.Navy.MovesRemaining, Is.EqualTo(navyRemaining));
        Assert.That(f.Shore.GetAllArmies(), Does.Not.Contain(f.Passenger));
        Assert.That(destination.GetAllArmies(), Is.EquivalentTo(movers));
        Assert.That(controllers.ArmyController.MoveOneStep(movers, destination, ref path, out _), Is.EqualTo(ActionState.Succeeded));
    }

    [Test]
    public void LandingStillRequiresPassengersOwnMoves()
    {
        var f = Transport(true);
        var land = World.Current.Map[2, 2];
        land.Terrain = MapBuilder.TerrainKinds["Road"];
        f.Passenger.MovesRemaining = 0;
        var controllers = TestUtilities.CreateControllerProvider();
        var movers = new List<Army> { f.Passenger };
        TestUtilities.Select(controllers, movers);
        IList<Tile> path = null;
        Assert.That(controllers.ArmyController.MoveOneStep(movers, land, ref path, out _), Is.EqualTo(ActionState.Failed));
        Assert.That(f.Passenger.Tile, Is.SameAs(f.Shore));
        Assert.That(f.Passenger.MovesRemaining, Is.Zero);
    }

    [Test]
    public void NavyCannotFollowPassengersOntoLand()
    {
        var f = Transport(false);
        var land = World.Current.Map[2, 2];
        land.Terrain = MapBuilder.TerrainKinds["Road"];
        AssertNoRoute(new List<Army> { f.Navy, f.Passenger }, land);
    }

    [Test]
    public void StrandedPassengersCannotCrossAnotherWaterTile()
    {
        var f = Transport(true);
        var land = World.Current.Map[4, 1];
        land.Terrain = MapBuilder.TerrainKinds["Road"];
        AssertNoRoute(new List<Army> { f.Passenger }, land);
    }

    [Test]
    public void LandArmyCannotEnterEmptyWater()
    {
        var f = Transport(true);
        var land = World.Current.Map[2, 2];
        land.Terrain = MapBuilder.TerrainKinds["Road"];
        var walker = Game.Current.Players[0].ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), land);
        AssertNoRoute(new List<Army> { walker }, f.Shore);
    }

    [Test]
    public void ConstrainedRouteStillHonorsSourceRejection()
    {
        var f = Transport(true);
        var land = World.Current.Map[2, 2];
        land.Terrain = MapBuilder.TerrainKinds["Road"];
        new DijkstraPathingStrategy().FindShortestRoute(World.Current.Map, new List<Army> { f.Passenger },
            land, out var route, out _, false, tile => tile != f.Shore);
        Assert.That(route, Is.Empty);
    }

    private static void AssertNoRoute(List<Army> movers, Tile target)
    {
        new DijkstraPathingStrategy().FindShortestRoute(World.Current.Map, movers, target, out var route, out _);
        Assert.That(route, Is.Empty);
    }

    private static (Army Navy, Army Passenger, Tile Shore, List<Army> Passengers) Transport(bool navyLeaves, int count = 1, string leader = "LightInfantry")
    {
        foreach (var tile in World.Current.Map)
        {
            tile.Terrain = MapBuilder.TerrainKinds["Water"];
            tile.City = null;
        }
        var start = World.Current.Map[1, 1];
        var shore = World.Current.Map[2, 1];
        var player = Game.Current.Players[0];
        var navy = player.ConscriptArmy(ArmyInfo.GetArmyInfo("Navy"), start);
        var passengers = Enumerable.Range(0, count)
            .Select(index => player.ConscriptArmy(ArmyInfo.GetArmyInfo(index == 0 ? leader : "LightInfantry"), start)).ToList();
        var passenger = passengers[0];
        var originalPassengerMoves = passenger.MovesRemaining;
        var controllers = TestUtilities.CreateControllerProvider();
        var group = new List<Army> { navy };
        group.AddRange(passengers);
        TestUtilities.Select(controllers, group);
        Assert.That(controllers.ArmyController.TryMove(group, shore), Is.EqualTo(MoveResult.Moved));
        Game.Current.DeselectArmies();
        Assert.That(passenger.MovesRemaining, Is.EqualTo(originalPassengerMoves - passenger.GetEffectiveMovementCost(shore)),
            "Retain the existing sailing movement debit; this fixture does not reset passenger moves.");
        if (navyLeaves)
        {
            var boat = new List<Army> { navy };
            TestUtilities.Select(controllers, boat);
            Assert.That(controllers.ArmyController.TryMove(boat, World.Current.Map[1, 1]), Is.EqualTo(MoveResult.Moved));
            Game.Current.DeselectArmies();
            Assert.That(shore.GetAllArmies(), Is.EquivalentTo(passengers));
        }
        return (navy, passenger, shore, passengers);
    }
}
