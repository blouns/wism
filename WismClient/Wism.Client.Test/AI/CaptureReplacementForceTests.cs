using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Wism.Client.AI.Framework;
using Wism.Client.AI.Services;
using Wism.Client.Commands.Armies;
using Wism.Client.Commands.Cities;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.AI;

[TestFixture, NonParallelizable]
public class CaptureReplacementForceTests
{
    private string previousDirectory;

    [SetUp]
    public void SetUp()
    {
        previousDirectory = Environment.CurrentDirectory;
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
    }

    [TearDown]
    public void TearDown() => Environment.CurrentDirectory = previousDirectory;

    [TestCase(1, 2)]
    [TestCase(2, 3)]
    public void DistantEmpireSuperiorityDoesNotDiscountAnOutnumberedReplacement(int attackers, int defenders)
    {
        var f = Create(attackers, 3, defenders, 3);
        AssertDiscountOnlyOdds(f);
        Assert.That(f.Module.GenerateBids(World.Current), Is.Empty);
        Assert.That(f.Module.GenerateCommands(f.Attackers, World.Current), Is.Empty);
    }

    [Test]
    public void RememberedTargetRechecksTheAllocatedForce()
    {
        var f = Create(2, 3, 2, 3);
        var bid = f.Module.GenerateBids(World.Current).Single();
        Assert.That(bid.Armies, Is.EquivalentTo(f.Attackers));
        var subset = f.Attackers.Take(1).ToList();
        var estimate = new CombatEstimator().EstimateAttack(subset, f.Target.Tile);
        Assert.That(estimate.WinProbability, Is.EqualTo(0.25).Within(0.000001));
        Assert.That(f.Module.GenerateCommands(subset, World.Current), Is.Empty,
            "A remembered bid must not authorize a smaller replacement force.");
    }

    [Test]
    public void AssembledEqualCountForceKeepsTheEndgameException()
    {
        var f = Create(2, 2, 2, 3);
        AssertDiscountOnlyOdds(f);
        AssertAttack(f);
    }

    [Test]
    public void SubstantialOutnumberedForceKeepsTheAttritionalFinishingAttack()
    {
        var f = Create(4, 3, 5, 3);
        AssertDiscountOnlyOdds(f);
        AssertAttack(f);
    }

    [Test]
    public void StrongOutnumberedHeroStillAttacksOnOrdinaryOdds()
    {
        var f = Create(1, 9, 2, 3, hero: true);
        Assert.That(f.Attackers.Single(), Is.TypeOf<Hero>());
        Assert.That(new CombatEstimator().EstimateAttack(f.Attackers, f.Target.Tile).WinProbability,
            Is.GreaterThanOrEqualTo(AiDifficultyPolicy.ForCurrentPlayer().CityAttackWinProbability));
        AssertAttack(f);
    }

    [Test]
    public void ReinforcementAtTheSameTileEnablesTheAttack()
    {
        var f = Create(1, 3, 2, 3);
        AssertDiscountOnlyOdds(f);
        Assert.That(f.Module.GenerateBids(World.Current), Is.Empty);
        var reinforcement = f.Player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), f.Attackers[0].Tile);
        reinforcement.Strength = 3;
        f.Attackers.Add(reinforcement);
        AssertAttack(f);
    }

    [Test]
    public void EqualCountDoesNotGrantDiscountOutsideEndgame()
    {
        var f = Create(2, 2, 2, 3, dominant: false);
        AssertDiscountOnlyOdds(f);
        Assert.That(f.Module.GenerateBids(World.Current), Is.Empty);
        Assert.That(f.Module.GenerateCommands(f.Attackers, World.Current), Is.Empty);
    }

    [Test]
    public void EmptyAdjacentCityRemainsImmediatelyCapturable()
    {
        var f = Create(1, 3, 0, 3);
        Assert.That(f.Module.GenerateBids(World.Current).Count(), Is.EqualTo(1));
        Assert.That(f.Module.GenerateCommands(f.Attackers, World.Current).OfType<CaptureCityCommand>().Count(), Is.EqualTo(1));
    }

    private static void AssertDiscountOnlyOdds(Fixture f)
    {
        var estimate = new CombatEstimator().EstimateAttack(f.Attackers, f.Target.Tile);
        var policy = AiDifficultyPolicy.ForCurrentPlayer();
        Assert.That(estimate.WinProbability, Is.GreaterThanOrEqualTo(policy.EndgameCityAttackWinProbability));
        Assert.That(estimate.WinProbability, Is.LessThan(policy.CityAttackWinProbability));
    }

    private static void AssertAttack(Fixture f)
    {
        var bid = f.Module.GenerateBids(World.Current).Single();
        Assert.That(bid.Armies, Is.EquivalentTo(f.Attackers));
        var attack = f.Module.GenerateCommands(bid.Armies, World.Current).OfType<AttackOnceCommand>().Single();
        Assert.That((attack.X, attack.Y), Is.EqualTo((f.Target.X, f.Target.Y)));
        Assert.That(attack.Armies, Is.EquivalentTo(f.Attackers));
    }

    private static Fixture Create(int attackers, int attackStrength, int defenders, int defenseStrength, bool dominant = true, bool hero = false)
    {
        var controllers = TestUtilities.CreateControllerProvider();
        Assert.That(TestUtilities.NewGame(controllers, TestUtilities.DefaultTestWorld), Is.EqualTo(ActionState.Succeeded));
        Assert.That(TestUtilities.StartTurn(controllers), Is.EqualTo(ActionState.Succeeded));
        var player = Player.Create(Clan.Create(ModFactory.FindClanInfo("Sirians")));
        var enemy = Player.Create(Clan.Create(ModFactory.FindClanInfo("LordBane")));
        Game.Current.Players.Clear();
        Game.Current.Players.Add(player);
        Game.Current.Players.Add(enemy);
        player.IsHuman = false;
        player.AiDifficulty = AiDifficultyTier.Lord;
        var map = new Tile[13, 9];
        for (var x = 0; x < 13; x++)
        for (var y = 0; y < 9; y++)
            map[x, y] = new Tile { Terrain = MapBuilder.TerrainKinds["Road"] };
        MapBuilder.AffixMapObjects(map);
        World.CreateWorld(map);
        AddCity(player, "Home", map[1, 1]);
        if (dominant)
        {
            AddCity(player, "Rear", map[1, 5]);
            AddCity(player, "Reserve", map[5, 1]);
        }
        var target = AddCity(enemy, "Objective", map[9, 5]);
        var force = Enumerable.Range(0, attackers).Select(_ => hero
            ? (Army)player.HireHero(map[8, 5])
            : player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), map[8, 5])).ToList();
        foreach (var army in force) army.Strength = attackStrength;
        for (var i = 0; i < defenders; i++)
            enemy.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), target.Tile).Strength = defenseStrength;
        Assert.That(Game.Current.GetCurrentPlayer(), Is.SameAs(player));
        Assert.That(Game.Current.GameState, Is.EqualTo(GameState.Ready));
        Assert.That(target.Tile.CanAttackHere(force), Is.True);
        Assert.That(target.MusterArmies().Count, Is.EqualTo(defenders));
        Assert.That(player.GetCities().Count, Is.EqualTo(dominant ? 3 : 1));
        var module = new CaptureModule(controllers.ArmyController, controllers.CityController,
            GarrisonPolicy.None, TestUtilities.CreateLogFactory().CreateLogger());
        return new Fixture(module, player, force, target);
    }

    private static City AddCity(Player owner, string name, Tile tile)
    {
        var city = City.Create(new CityInfo { ShortName = name, DisplayName = name,
            Income = 20, Defense = 0, ProductionInfos = Array.Empty<ProductionInfo>() });
        World.Current.AddCity(city, tile);
        owner.ClaimCity(city);
        city.Defense = 0;
        return city;
    }

    private sealed record Fixture(CaptureModule Module, Player Player, List<Army> Attackers, City Target);
}
