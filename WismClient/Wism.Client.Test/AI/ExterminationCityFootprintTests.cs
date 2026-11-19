using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Wism.Client.AI.Services;
using Wism.Client.AI.Tactical;
using Wism.Client.Commands.Armies;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules.Infos;
using Wism.Client.Pathing;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.AI;

[TestFixture, NonParallelizable]
public class ExterminationCityFootprintTests
{
    [TestCase(true)]
    [TestCase(false)]
    public void CityEdgeAttackUsesLegalFootprintAndPreservesOdds(bool favorable)
    {
        var cp = TestUtilities.CreateControllerProvider();
        TestUtilities.NewGame(cp, TestUtilities.DefaultTestWorld);
        var player = Game.Current.Players[0];
        var enemy = Game.Current.Players[1];
        foreach (var army in Game.Current.Players.SelectMany(p => p.GetArmies()).ToArray()) army.Kill();
        var city = enemy.GetCities().First();
        var defenderTile = city.Tile;
        var entry = city.GetTiles().First(t => t.X == city.X && t.Y == city.Y - 1);
        var approach = World.Current.Map[entry.X, entry.Y - 1];
        approach.Terrain = entry.Terrain;
        Assert.That(city.GetTiles(), Does.Not.Contain(approach));
        var attackers = new List<Army>();
        for (var i = 0; i < (favorable ? 8 : 1); i++)
            attackers.Add(player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), approach));
        for (var i = 0; i < (favorable ? 1 : 8); i++)
            enemy.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), defenderTile);
        var logger = TestUtilities.CreateLogFactory().CreateLogger();
        var pathing = new AStarPathingStrategy();
        var module = new ExterminationModule(new PathfindingService(pathing), pathing, cp.ArmyController, logger);
        Assert.That(entry.CanAttackHere(attackers), Is.True);
        var commands = module.GenerateCommands(attackers, World.Current).ToList();
        Assert.That(commands.Any(c => c is AttackOnceCommand), Is.EqualTo(favorable));
        Assert.That(module.GenerateBids(World.Current).Any(), Is.EqualTo(favorable));
        if (!favorable) Assert.That(module.LastBlockingReason, Is.EqualTo("low-odds-city-attack"));
    }
}
