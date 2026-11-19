using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Wism.Client.AI.Services;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.AI;

[TestFixture, NonParallelizable]
public class CityThreatReachTests
{
    [TestCase(true, 1, false)]
    [TestCase(true, 2, false)]
    [TestCase(false, 1, false)]
    [TestCase(false, 2, false)]
    [TestCase(true, 1, true)]
    [TestCase(true, 2, true)]
    [TestCase(false, 1, true)]
    [TestCase(false, 2, true)]
    public void CityRetainsDefenderOnlyWhenDistantEnemyCanArrive(bool capital, int count, bool waterBarrier)
    {
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        Game.CreateDefaultGame(TestUtilities.DefaultTestWorld);
        var map = new Tile[19, 7];
        for (var x = 0; x < map.GetLength(0); x++)
            for (var y = 0; y < map.GetLength(1); y++)
                map[x, y] = new Tile { Terrain = MapBuilder.TerrainKinds[y == 3 ? "Road" : "Water"] };
        MapBuilder.AffixMapObjects(map);
        World.CreateWorld(map);
        var player = Game.Current.Players[0];
        player.Capitol = null;
        Game.Current.Players.Clear();
        Game.Current.Players.Add(player);
        var enemyPlayer = Player.Create(Clan.Create(ModFactory.FindClanInfo("Elvallie")));
        Game.Current.Players.Add(enemyPlayer);
        if (!capital) player.ClaimCity(AddCity("Home", map[15, 3]));
        var city = AddCity("BorderCity", map[2, 3]);
        player.ClaimCity(city);
        var defenders = Enumerable.Range(0, count)
            .Select(_ => player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), city.Tile)).ToList();
        var enemy = enemyPlayer.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), map[10, 3]);
        enemy.MovesRemaining = 0; // Next-turn danger uses renewed movement, not this turn's remainder.
        if (waterBarrier) map[7, 3].Terrain = MapBuilder.TerrainKinds["Water"];
        Assert.That(city == player.Capitol, Is.EqualTo(capital));
        Assert.That(Math.Abs(enemy.X - city.X) + Math.Abs(enemy.Y - city.Y), Is.GreaterThan(6));
        Assert.That(city.MusterArmies(), Is.EquivalentTo(defenders));

        var policy = new GarrisonPolicy();
        var mobile = policy.GetMobileArmies(defenders);
        Assert.That(mobile.Count, Is.EqualTo(waterBarrier ? count : count - 1),
            "Do not empty a reachable city, or pin defenders behind an impassable barrier.");
        var subsetMobile = defenders.SelectMany(army => policy.GetMobileArmies(new List<Army> { army }));
        Assert.That(subsetMobile, Is.EquivalentTo(mobile), "Subset queries must not release the reserved defender.");
    }

    private static City AddCity(string name, Tile tile)
    {
        var city = City.Create(new CityInfo
        {
            ShortName = name, DisplayName = name, ProductionInfos = Array.Empty<ProductionInfo>()
        });
        World.Current.AddCity(city, tile);
        return city;
    }
}
