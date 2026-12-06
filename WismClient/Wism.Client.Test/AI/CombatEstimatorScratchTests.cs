using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Wism.Client.AI.Services;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules;

namespace Wism.Client.Test.AI;

[TestFixture]
public sealed class CombatEstimatorScratchTests
{
    [SetUp]
    public void Setup()
    {
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        Game.CreateDefaultGame();
    }

    [Test]
    public void InterleavedEstimatesMatchFreshEstimatesAndLeaveInputsUntouched()
    {
        var map = new Tile[6, 6];
        var grass = Terrain.Create(ModFactory.FindTerrainInfo("Grass"));
        for (int x = 0; x < 6; x++)
            for (int y = 0; y < 6; y++) map[x, y] = new Tile { X = x, Y = y, Terrain = grass };
        World.CreateWorld(map);
        var player = Game.Current.GetCurrentPlayer();
        var enemy = Game.Current.Players.First(value => value != player);

        var small = new List<Army> { player.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), map[0, 0]) };
        var large = Enumerable.Range(0, 5)
            .Select(_ => player.ConscriptArmy(ModFactory.FindArmyInfo("HeavyInfantry"), map[0, 1])).ToList();
        var weak = map[3, 3];
        var strong = map[5, 5];
        enemy.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), weak);
        foreach (var name in new[] { "HeavyInfantry", "LightInfantry", "Cavalry", "HeavyInfantry" })
            enemy.ConscriptArmy(ModFactory.FindArmyInfo(name), strong);
        // A friendly resident is filtered from the defenders without being removed from the tile.
        player.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), strong);

        var cases = new[] { (large, strong), (small, weak), (large, weak), (small, strong), (large, strong) };
        var expected = cases.Select(c => Snapshot(new CombatEstimator().EstimateAttack(new List<Army>(c.Item1), c.Item2))).ToList();
        var largeOrder = large.ToList();
        var strongResidents = strong.Armies.ToList();

        var shared = new CombatEstimator();
        for (var round = 0; round < 2; round++)
            for (var i = 0; i < cases.Length; i++)
                Assert.That(Snapshot(shared.EstimateAttack(cases[i].Item1, cases[i].Item2)), Is.EqualTo(expected[i]), $"case {i} round {round}");

        Assert.That(large, Is.EqualTo(largeOrder), "Caller attacker list must keep its order");
        Assert.That(strong.Armies, Is.EqualTo(strongResidents), "Tile residents must be unchanged");
        Assert.That(expected[0].Item3, Is.EqualTo(4));
    }

    private static (double, int, int) Snapshot(CombatEstimate estimate) =>
        (estimate.WinProbability, estimate.AttackerCount, estimate.DefenderCount);
}
