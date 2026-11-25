using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Wism.Client.AI.Services;
using Wism.Client.Core;
using Wism.Client.Controllers;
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

    [TestCase(13, 1, false, false, 0)]
    [TestCase(13, 1, false, true, 0)]
    [TestCase(22, 1, false, false, 1)]
    [TestCase(22, 1, false, true, 1)]
    [TestCase(13, 1, true, false, 1)]
    [TestCase(13, 1, true, true, 1)]
    [TestCase(13, 2, false, false, 2)]
    [TestCase(13, 2, false, true, 2)]
    public void LastDefenderHasTwoTurnReactionWindow(int enemyX, int count, bool barrier,
        bool selected, int expectedMobile)
    {
        var f = CreateReactionFixture(enemyX, count, barrier);
        if (selected)
            Assert.That(TestUtilities.Select(f.Controllers, f.Defenders), Is.EqualTo(ActionState.Succeeded));
        var positions = f.Defenders.Select(a => a.Tile).ToArray();
        var movement = f.Defenders.Select(a => a.MovesRemaining).ToArray();
        var policy = new GarrisonPolicy();
        Assert.That(policy.GetMobileArmies(f.Defenders).Count, Is.EqualTo(expectedMobile));
        Assert.That(f.Defenders.SelectMany(a => policy.GetMobileArmies(new List<Army> { a })).Count(),
            Is.EqualTo(expectedMobile), "Whole-city residents determine the window, even for subset queries.");
        Assert.That(f.Defenders.Select(a => a.Tile), Is.EqualTo(positions));
        Assert.That(f.Defenders.Select(a => a.MovesRemaining), Is.EqualTo(movement));
        Assert.That(f.Enemy.MovesRemaining, Is.Zero, "Threat queries must not renew or move the enemy.");
    }

    [Test]
    public void TwoTurnThreatCanExecuteLegalApproachAndAttack()
    {
        // The fixture starts before this enemy has ever ended a turn.
        // Give its first turn the normal allowance; later renewal uses EndTurn.
        var f = CreateReactionFixture(13, 1, false);
        f.Enemy.MovesRemaining = f.Enemy.Moves;
        var cp = f.Controllers;
        var attacker = new List<Army> { f.Enemy };
        Assert.That(TestUtilities.EndTurn(cp.CommandController, cp.GameController), Is.EqualTo(ActionState.Succeeded));
        Assert.That(TestUtilities.StartTurn(cp), Is.EqualTo(ActionState.Succeeded));
        Assert.That(Game.Current.GetCurrentPlayer(), Is.SameAs(f.Enemy.Player));
        Assert.That(f.Enemy.MovesRemaining, Is.EqualTo(8));
        Assert.That(TestUtilities.Select(cp, attacker), Is.EqualTo(ActionState.Succeeded));
        for (var x = 12; x >= 5; x--)
            Assert.That(TestUtilities.MoveUntilDone(cp.CommandController, cp.ArmyController, attacker, x, 3),
                Is.EqualTo(ActionState.Succeeded));
        Assert.That(f.Enemy.MovesRemaining, Is.Zero);
        Assert.That(f.Enemy.Tile.City, Is.Null, "One enemy turn cannot reach the city.");
        Assert.That(TestUtilities.EndTurn(cp.CommandController, cp.GameController), Is.EqualTo(ActionState.Succeeded));
        Assert.That(TestUtilities.StartTurn(cp), Is.EqualTo(ActionState.Succeeded));
        Assert.That(TestUtilities.EndTurn(cp.CommandController, cp.GameController), Is.EqualTo(ActionState.Succeeded));
        Assert.That(TestUtilities.StartTurn(cp), Is.EqualTo(ActionState.Succeeded));
        Assert.That(Game.Current.GetCurrentPlayer(), Is.SameAs(f.Enemy.Player));
        Assert.That(TestUtilities.Select(cp, attacker), Is.EqualTo(ActionState.Succeeded));
        Assert.That(TestUtilities.MoveUntilDone(cp.CommandController, cp.ArmyController, attacker, 4, 3),
            Is.EqualTo(ActionState.Succeeded));
        Assert.That(TestUtilities.AttackUntilDone(cp.CommandController, cp.ArmyController, attacker, 3, 3),
            Is.AnyOf(ActionState.Succeeded, ActionState.Failed));
        Assert.That(f.Enemy.IsDead || f.Defenders[0].IsDead, Is.True, "A legal battle must actually occur.");
    }

    private static (ControllerProvider Controllers, List<Army> Defenders, Army Enemy) CreateReactionFixture(
        int enemyX, int count, bool barrier)
    {
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        var cp = TestUtilities.CreateControllerProvider();
        Assert.That(TestUtilities.NewGame(cp, TestUtilities.DefaultTestWorld), Is.EqualTo(ActionState.Succeeded));
        Assert.That(TestUtilities.StartTurn(cp), Is.EqualTo(ActionState.Succeeded));
        var player = Game.Current.GetCurrentPlayer();
        var map = new Tile[29, 7];
        for (var x = 0; x < map.GetLength(0); x++)
            for (var y = 0; y < map.GetLength(1); y++)
                map[x, y] = new Tile { Terrain = MapBuilder.TerrainKinds[y == 3 ? "Road" : "Water"] };
        MapBuilder.AffixMapObjects(map);
        World.CreateWorld(map);
        player.Capitol = null;
        Game.Current.Players.Clear();
        Game.Current.Players.Add(player);
        var enemyPlayer = Player.Create(Clan.Create(ModFactory.FindClanInfo("Elvallie")));
        Game.Current.Players.Add(enemyPlayer);
        player.ClaimCity(AddCity("Home", map[26, 3]));
        enemyPlayer.ClaimCity(AddCity("EnemyHome", map[25, 6]));
        var city = AddCity("ReactionCity", map[2, 3]);
        player.ClaimCity(city);
        var defenders = Enumerable.Range(0, count)
            .Select(_ => player.ConscriptArmy(ArmyInfo.GetArmyInfo("HeavyInfantry"), map[3, 3])).ToList();
        var enemy = enemyPlayer.ConscriptArmy(ArmyInfo.GetArmyInfo("HeavyInfantry"), map[enemyX, 3]);
        enemy.Moves = 8;
        enemy.MovesRemaining = 0;
        if (barrier) map[7, 3].Terrain = MapBuilder.TerrainKinds["Water"];
        return (cp, defenders, enemy);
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
