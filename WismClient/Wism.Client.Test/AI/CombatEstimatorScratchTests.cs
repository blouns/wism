using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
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

    [Test]
    public void DecisionScopedEstimatesMatchUnscopedEstimatesAndExpireWithTheScope()
    {
        var map = new Tile[6, 6];
        var grass = Terrain.Create(ModFactory.FindTerrainInfo("Grass"));
        for (int x = 0; x < 6; x++)
            for (int y = 0; y < 6; y++) map[x, y] = new Tile { X = x, Y = y, Terrain = grass };
        World.CreateWorld(map);
        var player = Game.Current.GetCurrentPlayer();
        var enemy = Game.Current.Players.First(value => value != player);

        var small = new List<Army> { player.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), map[0, 0]) };
        var large = Enumerable.Range(0, 3)
            .Select(_ => player.ConscriptArmy(ModFactory.FindArmyInfo("HeavyInfantry"), map[0, 1])).ToList();
        var enemyStack = new List<Army> { enemy.ConscriptArmy(ModFactory.FindArmyInfo("Cavalry"), map[1, 5]) };
        var mixed = map[3, 3];
        var empty = map[4, 4];
        foreach (var name in new[] { "HeavyInfantry", "LightInfantry", "Cavalry" })
            enemy.ConscriptArmy(ModFactory.FindArmyInfo(name), mixed);
        player.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), mixed);

        // Same tile from both clans: the cached defender side must be keyed by the attacking clan.
        var cases = new[] { (large, mixed), (enemyStack, mixed), (small, mixed), (small, empty), (enemyStack, empty), (large, mixed) };
        var estimator = new CombatEstimator();
        var expected = cases.Select(c => Snapshot(estimator.EstimateAttack(c.Item1, c.Item2))).ToList();

        var begin = typeof(CombatEstimator).GetMethod("BeginDecision", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.That(begin, Is.Not.Null, "CombatEstimator must expose a decision scope");
        using (var scope = (IDisposable)begin.Invoke(null, null))
        {
            Assert.That(scope, Is.Not.Null);
            Assert.That(begin.Invoke(null, null), Is.Null, "A nested scope must reuse the outer scope");
            for (var round = 0; round < 2; round++)
                for (var i = 0; i < cases.Length; i++)
                    Assert.That(Snapshot(new CombatEstimator().EstimateAttack(cases[i].Item1, cases[i].Item2)),
                        Is.EqualTo(expected[i]), $"case {i} round {round}");
        }

        // After the scope ends, a board change must be visible again.
        enemy.ConscriptArmy(ModFactory.FindArmyInfo("HeavyInfantry"), empty);
        Assert.That(estimator.EstimateAttack(small, empty).DefenderCount, Is.EqualTo(1));
    }

    [Test]
    public void TableEstimatesMatchTheReferenceRecursionBitForBit()
    {
        var map = new Tile[8, 8];
        var grass = Terrain.Create(ModFactory.FindTerrainInfo("Grass"));
        for (int x = 0; x < 8; x++)
            for (int y = 0; y < 8; y++) map[x, y] = new Tile { X = x, Y = y, Terrain = grass };
        World.CreateWorld(map);
        var player = Game.Current.GetCurrentPlayer();
        var enemy = Game.Current.Players.First(value => value != player);
        var kinds = new[] { "LightInfantry", "HeavyInfantry", "ElvenArchers", "Cavalry", "DwarvenLegion", "GiantWarriors", "Pegasus", "Undead" };

        // Terrain, personal bonuses and clan bonuses vary; the 20-defender stack outgrows the scratch buffers.
        var targets = new List<Tile>();
        var terrains = new[] { "Forest", "Hill", "Marsh", "Grass" };
        var sizes = new[] { 1, 3, 7, 20 };
        for (var i = 0; i < terrains.Length; i++)
        {
            var tile = map[4 + (i % 2), 4 + (i / 2)];
            tile.Terrain = Terrain.Create(ModFactory.FindTerrainInfo(terrains[i]));
            for (var n = 0; n < sizes[i]; n++) enemy.ConscriptArmy(ModFactory.FindArmyInfo(kinds[(n * 3 + i) % kinds.Length]), tile);
            targets.Add(tile);
        }

        var stacks = new[] { 1, 2, 5, 18 }.Select((size, s) => Enumerable.Range(0, size)
            .Select(n => player.ConscriptArmy(ModFactory.FindArmyInfo(kinds[(n + s) % kinds.Length]), map[s, 0])).ToList()).ToList();

        var begin = typeof(CombatEstimator).GetMethod("BeginDecision", BindingFlags.Static | BindingFlags.NonPublic);
        for (var scoped = 0; scoped < 2; scoped++)
        {
            using (scoped == 1 ? (IDisposable)begin.Invoke(null, null) : null)
            {
                foreach (var stack in stacks)
                    foreach (var target in targets)
                    {
                        var actual = new CombatEstimator().EstimateAttack(stack, target);
                        var expected = ReferenceWinProbability(stack, target);
                        Assert.That(BitConverter.DoubleToInt64Bits(actual.WinProbability),
                            Is.EqualTo(BitConverter.DoubleToInt64Bits(expected)),
                            $"{stack.Count} attackers on {target.Terrain.ShortName}, scoped={scoped}");
                    }
            }
        }
    }

    // The pre-table algorithm: memoized recursion over per-cell clamped strengths.
    private static double ReferenceWinProbability(List<Army> attackers, Tile target)
    {
        var defenders = target.MusterArmy().Where(a => a.Clan != attackers[0].Clan).ToList();
        defenders.Sort(new Wism.Client.Comparers.ByArmyBattleOrder(target));
        var ordered = attackers.ToList();
        ordered.Sort(new Wism.Client.Comparers.ByArmyBattleOrder(target));
        var attackModifier = Wism.Client.Core.Armies.WarStrategies.CombatModifiers.ForceCombatModifier.Attack(ordered, target);
        var defenseModifier = Wism.Client.Core.Armies.WarStrategies.CombatModifiers.ForceCombatModifier.Defense(defenders, target);
        var memo = new double?[ordered.Count + 1, defenders.Count + 1];
        int Clamp(int value) => Math.Min(Army.MaxStrength, Math.Max(0, value));
        double P(int a, int d)
        {
            if (d >= defenders.Count) return 1.0;
            if (a >= ordered.Count) return 0.0;
            if (memo[a, d].HasValue) return memo[a, d].Value;
            var attack = Clamp(Math.Max(1, ordered[a].Strength + ordered[a].GetTerrainCombatModifier(target)) + attackModifier);
            var defense = Clamp(Math.Max(1, defenders[d].Strength + defenders[d].GetTerrainCombatModifier(target)) + defenseModifier);
            var win = CombatEstimator.EstimateDuelWinProbability(attack, defense);
            var value = (win * P(a, d + 1)) + ((1.0 - win) * P(a + 1, d));
            memo[a, d] = value;
            return value;
        }

        return P(0, 0);
    }

    private static (double, int, int) Snapshot(CombatEstimate estimate) =>
        (estimate.WinProbability, estimate.AttackerCount, estimate.DefenderCount);
}
