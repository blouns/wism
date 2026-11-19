using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Wism.Client.AI.Services;
using Wism.Client.AI.Tactical;
using Wism.Client.Commands.Armies;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;
using Wism.Client.Pathing;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.AI;

[TestFixture, NonParallelizable]
public class RallyGarrisonRegressionTests
{
    [TestCase(false)]
    [TestCase(true)]
    public void RallyCountsOnlyAvailableReinforcements(bool reserveEnabled)
    {
        var cp = TestUtilities.CreateControllerProvider();
        TestUtilities.NewGame(cp, TestUtilities.DefaultTestWorld);
        var player = Game.Current.Players[0];
        var enemy = Game.Current.Players[1];
        foreach (var a in Game.Current.Players.SelectMany(p => p.GetArmies()).ToArray()) a.Kill();
        var city = player.GetCities().First();
        var home = city.Tile;
        var moverTile = World.Current.Map[home.X + 3, home.Y + 2];
        var receiverTile = World.Current.Map[home.X + 2, home.Y + 2];
        var threatTile = World.Current.Map[home.X - 1, home.Y + 1];
        moverTile.Terrain = receiverTile.Terrain = threatTile.Terrain = MapBuilder.TerrainKinds["Grass"];
        Assert.That(threatTile.City, Is.Null);
        Assert.That(moverTile.City, Is.Null);
        Assert.That(receiverTile.City, Is.Null);
        var guard = player.ConscriptArmy(ArmyInfo.GetArmyInfo("HeavyInfantry"), home);
        var mover = player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), moverTile);
        var receiver = player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), receiverTile);
        enemy.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), threatTile);
        var policy = reserveEnabled ? new GarrisonPolicy() : GarrisonPolicy.None;
        Assert.That(policy.GetMobileArmies(new List<Army> { guard }).Count, Is.EqualTo(reserveEnabled ? 0 : 1));
        var module = new RallyModule(cp.ArmyController, new AStarPathingStrategy(), policy,
            TestUtilities.CreateLogFactory().CreateLogger());
        var commands = module.GenerateCommands(new List<Army> { mover }, World.Current).OfType<MoveOnceCommand>().ToList();
        Assert.That(commands, Has.Count.EqualTo(1));
        Assert.That(commands[0].X, Is.EqualTo(receiverTile.X));
        Assert.That(commands[0].Y, Is.EqualTo(receiverTile.Y));
        // With no mobile receiver left, a reserved garrison must not become a fallback rendezvous.
        receiver.Kill();
        var fallback = module.GenerateCommands(new List<Army> { mover }, World.Current).OfType<MoveOnceCommand>().ToList();
        Assert.That(fallback.Count, Is.EqualTo(reserveEnabled ? 0 : 1));
    }
}
