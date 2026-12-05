using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Wism.Client.Commands.Armies;
using Wism.Client.Comparers;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.Core.Armies.WarStrategies;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.Controller;

[TestFixture]
public class NavalCombatEligibilityTests
{
    private Tile origin;
    private Tile target;
    private Player owner;
    private Player rival;

    [SetUp]
    public void Setup()
    {
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        Game.CreateDefaultGame("TestWorld");
        var map = new Tile[6, 6];
        for (int x = 0; x < 6; x++)
            for (int y = 0; y < 6; y++)
                map[x, y] = new Tile { X = x, Y = y, Terrain = MapBuilder.TerrainKinds["Road"] };
        World.CreateWorld(map);
        origin = map[1, 2];
        origin.Terrain = MapBuilder.TerrainKinds["Water"];
        target = map[2, 2];
        owner = Game.Current.Players[0];
        rival = Game.Current.Players[1];
    }

    [TestCase(false)]
    [TestCase(true)]
    public void NavyOnlyLandAttackRefusesWithoutStateOrRandomMutation(bool city)
    {
        if (city) AddCity();
        else rival.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), target);
        var navy = owner.ConscriptArmy(ArmyInfo.GetArmyInfo("Navy"), origin);
        var controller = TestUtilities.CreateControllerProvider().ArmyController;
        Game.Current.SelectArmies(new List<Army> { navy });
        var before = Snapshot();
        var prep = new PrepareForBattleCommand(controller, Game.Current.GetSelectedArmies(), target.X, target.Y);
        var attack = new AttackOnceCommand(controller, Game.Current.GetSelectedArmies(), target.X, target.Y);
        var complete = new CompleteBattleCommand(controller, attack);
        Assert.That(target.CanAttackHere(new List<Army> { navy }), Is.False);
        Assert.That(prep.Execute(), Is.EqualTo(ActionState.Failed));
        Assert.That(attack.Execute(), Is.EqualTo(ActionState.Failed));
        Assert.That(complete.Execute(), Is.EqualTo(ActionState.Failed));
        Assert.That(JToken.DeepEquals(before, Snapshot()), Is.True);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void MixedLandAttackOnlyPassengersFightAndAdvance(bool city)
    {
        if (city) AddCity();
        var defender = rival.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), target);
        var navy = owner.ConscriptArmy(ArmyInfo.GetArmyInfo("Navy"), origin);
        var passenger = owner.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), origin);
        navy.MovesRemaining = 0;
        var passengerMoves = passenger.MovesRemaining;
        var navyHp = navy.HitPoints;
        var random = new BattleRandom(true);
        Game.Current.Random = random;
        var controller = TestUtilities.CreateControllerProvider().ArmyController;
        Game.Current.SelectArmies(new List<Army> { navy, passenger });
        var prep = new PrepareForBattleCommand(controller, Game.Current.GetSelectedArmies(), target.X, target.Y);
        var attack = new AttackOnceCommand(controller, Game.Current.GetSelectedArmies(), target.X, target.Y);
        var complete = new CompleteBattleCommand(controller, attack);
        Assert.That(prep.Armies, Is.EqualTo(new[] { passenger }), "Native preparation uses this participant list.");
        Assert.That(attack.OriginalAttackingArmies, Is.EqualTo(new[] { passenger }), "Battle presentation must not include the carrier.");
        Assert.That(target.CanAttackHere(Game.Current.GetSelectedArmies()), Is.True);
        Assert.That(prep.Execute(), Is.EqualTo(ActionState.Succeeded));
        Assert.That(Game.Current.GetSelectedArmies(), Is.EqualTo(new[] { passenger }));
        Assert.That(origin.Armies, Does.Contain(navy));
        Assert.That(attack.Execute(), Is.EqualTo(ActionState.Succeeded));
        Assert.That(defender.IsDead, Is.True);
        Assert.That(random.Calls, Is.GreaterThan(0));
        Assert.That(complete.Execute(), Is.EqualTo(ActionState.Succeeded));
        Assert.That(passenger.Tile, Is.SameAs(target));
        Assert.That(passenger.MovesRemaining, Is.EqualTo(passengerMoves - passenger.GetEffectiveMovementCost(target)));
        Assert.That(navy.Tile, Is.SameAs(origin));
        Assert.That(navy.MovesRemaining, Is.Zero);
        Assert.That(navy.HitPoints, Is.EqualTo(navyHp));
        Assert.That(navy.IsDead, Is.False);
        Assert.That(origin.GetAllArmies(), Is.EqualTo(new[] { navy }));
        Assert.That(target.GetAllArmies(), Is.EqualTo(new[] { passenger }));
        Assert.That(owner.GetArmies().Count(a => ReferenceEquals(a, navy)), Is.EqualTo(1));
        if (city) Assert.That(target.City.Player, Is.SameAs(owner));
    }

    [Test]
    public void PassengerDefeatDoesNotCommitCarrierToLandBattle()
    {
        var defender = rival.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), target);
        var navy = owner.ConscriptArmy(ArmyInfo.GetArmyInfo("Navy"), origin);
        var passenger = owner.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), origin);
        var navyMoves = navy.MovesRemaining;
        Game.Current.Random = new BattleRandom(false);
        var controller = TestUtilities.CreateControllerProvider().ArmyController;
        Game.Current.SelectArmies(new List<Army> { navy, passenger });
        var prep = new PrepareForBattleCommand(controller, Game.Current.GetSelectedArmies(), target.X, target.Y);
        var attack = new AttackOnceCommand(controller, Game.Current.GetSelectedArmies(), target.X, target.Y);
        Assert.That(prep.Execute(), Is.EqualTo(ActionState.Succeeded));
        Assert.That(attack.Execute(), Is.EqualTo(ActionState.Failed));
        Assert.That(passenger.IsDead, Is.True);
        Assert.That(defender.IsDead, Is.False);
        Assert.That(navy.IsDead, Is.False);
        Assert.That(navy.Tile, Is.SameAs(origin));
        Assert.That(navy.MovesRemaining, Is.EqualTo(navyMoves));
        Assert.That(origin.GetAllArmies(), Is.EqualTo(new[] { navy }));
        Assert.That(Game.Current.GameState, Is.EqualTo(GameState.Ready));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void DirectWarEntryRejectsNavalLandForceBeforeMutation(bool wholeBattle)
    {
        rival.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), target);
        var navy = owner.ConscriptArmy(ArmyInfo.GetArmyInfo("Navy"), origin);
        var passenger = owner.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), origin);
        var force = new List<Army> { navy, passenger };
        var before = Snapshot();
        var war = new DefaultWarStrategy();
        Assert.Throws<ArgumentException>(() =>
        {
            if (wholeBattle) war.Attack(force, target);
            else war.AttackOnce(force, target);
        });
        Assert.That(JToken.DeepEquals(before, Snapshot()), Is.True);
        Assert.That(force, Is.EqualTo(new[] { navy, passenger }));
    }

    [Test]
    public void LegalWaterBattleFightsPassengerBeforeNavy()
    {
        target.Terrain = MapBuilder.TerrainKinds["Water"];
        rival.ConscriptArmy(ArmyInfo.GetArmyInfo("Navy"), target);
        var navy = owner.ConscriptArmy(ArmyInfo.GetArmyInfo("Navy"), origin);
        var passenger = owner.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), origin);
        var force = new List<Army> { navy, passenger };
        Game.Current.Random = new BattleRandom(false);
        Assert.That(target.CanAttackHere(force), Is.True);
        new DefaultWarStrategy().AttackOnce(force, target);
        Assert.That(passenger.IsDead, Is.True);
        Assert.That(navy.IsDead, Is.False);
        Assert.That(force, Is.EqualTo(new[] { navy }));
    }

    [Test]
    public void NavalBattleOrderIsLastButCoreViewingOrderIsUnchanged()
    {
        target.Terrain = MapBuilder.TerrainKinds["Water"];
        var navy = owner.ConscriptArmy(ArmyInfo.GetArmyInfo("Navy"), origin);
        var passenger = owner.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), origin);
        var hero = owner.HireHero(origin);
        var force = new List<Army> { navy, hero, passenger };
        force.Sort(new ByArmyBattleOrder(target));
        Assert.That(force, Is.EqualTo(new Army[] { passenger, hero, navy }));
        Assert.That(new ByArmyBattleOrder(target).Compare(navy, navy), Is.Zero);
        force.Sort(new ByArmyViewingOrder());
        Assert.That(force[0], Is.SameAs(hero), "Core viewing order is separate from the native navy-top renderer.");
    }

    [Test]
    public void LegalWaterDefenseAlsoPlacesNavyLast()
    {
        target.Terrain = MapBuilder.TerrainKinds["Water"];
        var defendingNavy = rival.ConscriptArmy(ArmyInfo.GetArmyInfo("Navy"), target);
        var defendingPassenger = rival.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), target);
        var navy = owner.ConscriptArmy(ArmyInfo.GetArmyInfo("Navy"), origin);
        Game.Current.Random = new BattleRandom(true);
        new DefaultWarStrategy().AttackOnce(new List<Army> { navy }, target);
        Assert.That(defendingPassenger.IsDead, Is.True);
        Assert.That(defendingNavy.IsDead, Is.False);
        Assert.That(navy.IsDead, Is.False);
    }

    [Test]
    public void OrdinaryLandAttackKeepsTheSelectedForce()
    {
        origin.Terrain = MapBuilder.TerrainKinds["Road"];
        var defender = rival.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), target);
        var passenger = owner.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), origin);
        Game.Current.Random = new BattleRandom(true);
        var controller = TestUtilities.CreateControllerProvider().ArmyController;
        Game.Current.SelectArmies(new List<Army> { passenger });
        var prep = new PrepareForBattleCommand(controller, Game.Current.GetSelectedArmies(), target.X, target.Y);
        var attack = new AttackOnceCommand(controller, Game.Current.GetSelectedArmies(), target.X, target.Y);
        var complete = new CompleteBattleCommand(controller, attack);
        Assert.That(prep.Execute(), Is.EqualTo(ActionState.Succeeded));
        Assert.That(attack.Execute(), Is.EqualTo(ActionState.Succeeded));
        Assert.That(complete.Execute(), Is.EqualTo(ActionState.Succeeded));
        Assert.That(defender.IsDead, Is.True);
        Assert.That(Game.Current.GetSelectedArmies(), Is.EqualTo(new[] { passenger }));
        Assert.That(passenger.Tile, Is.SameAs(target));
    }

    [Test]
    public void ExhaustedPassengerCannotAttackLandUsingCarrierBudget()
    {
        rival.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), target);
        var navy = owner.ConscriptArmy(ArmyInfo.GetArmyInfo("Navy"), origin);
        var passenger = owner.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), origin);
        passenger.MovesRemaining = 0;
        Assert.That(target.CanAttackHere(new List<Army> { navy, passenger }), Is.False);
    }

    private void AddCity()
    {
        var city = City.Create(new CityInfo { ShortName = "NavalTarget", DisplayName = "Naval Target", Defense = 1, Income = 10,
            ProductionInfos = Array.Empty<ProductionInfo>() });
        World.Current.AddCity(city, target);
        rival.ClaimCity(city);
    }

    private static JObject Snapshot()
    {
        var snapshot = JObject.FromObject(Game.Current.Snapshot());
        snapshot.Remove("Timestamp");
        return snapshot;
    }

    private sealed class BattleRandom : Random
    {
        private readonly bool attackerWins;
        public int Calls { get; private set; }
        public BattleRandom(bool attackerWins) { this.attackerWins = attackerWins; }
        public override int Next(int minValue, int maxValue)
        {
            bool attackerRoll = Calls++ % 2 == 0;
            return attackerRoll == attackerWins ? maxValue - 1 : minValue;
        }
    }
}
