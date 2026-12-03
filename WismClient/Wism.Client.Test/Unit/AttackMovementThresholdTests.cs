using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Wism.Client.Commands.Armies;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.Data;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.Unit;

[TestFixture, NonParallelizable]
public class AttackMovementThresholdTests
{
    [SetUp]
    public void Setup() => Game.CreateDefaultGame(TestUtilities.DefaultTestWorld);

    [TestCase("Road", "LightInfantry", 0, false)]
    [TestCase("Road", "LightInfantry", 1, false)]
    [TestCase("Road", "LightInfantry", 2, true)]
    [TestCase("Grass", "LightInfantry", 1, false)]
    [TestCase("Grass", "LightInfantry", 2, true)]
    [TestCase("Forest", "LightInfantry", 3, false)]
    [TestCase("Forest", "LightInfantry", 4, true)]
    [TestCase("Hill", "LightInfantry", 5, false)]
    [TestCase("Hill", "LightInfantry", 6, true)]
    [TestCase("Hill", "Griffins", 1, false)]
    [TestCase("Hill", "Griffins", 2, true)]
    public void DefendedTarget_RequiresTwoOrEffectiveEntryCost(
        string terrain, string type, int moves, bool expected)
    {
        var (controller, attackers, target) = Arrange(type, terrain, moves, false, true);
        var before = State();
        Assert.That(target.CanAttackHere(attackers), Is.EqualTo(expected));
        Assert.That(JToken.DeepEquals(before, State()), Is.True, "Eligibility must not mutate game or RNG.");
        var result = new PrepareForBattleCommand(controller, attackers, target.X, target.Y).Execute();
        Assert.That(result, Is.EqualTo(expected ? ActionState.Succeeded : ActionState.Failed));
        if (!expected) Assert.That(JToken.DeepEquals(before, State()), Is.True);
    }

    [TestCase(false, false, 0, false)]
    [TestCase(false, false, 1, false)]
    [TestCase(false, false, 2, true)]
    [TestCase(false, true, 1, false)]
    [TestCase(false, true, 2, true)]
    [TestCase(true, false, 1, false)]
    [TestCase(true, false, 2, true)]
    [TestCase(true, true, 1, false)]
    [TestCase(true, true, 2, true)]
    public void CityThreshold_IsSameForHumanAiAndDefendedEmpty(
        bool human, bool defended, int moves, bool expected)
    {
        Game.Current.GetCurrentPlayer().IsHuman = human;
        var (controller, attackers, target) = Arrange("LightInfantry", "Castle", moves, true, defended);
        Assert.That(attackers[0].GetEffectiveMovementCost(target), Is.EqualTo(1));
        Assert.That(target.CanAttackHere(attackers), Is.EqualTo(expected));
        var before = State();
        Assert.That(new PrepareForBattleCommand(controller, attackers, target.X, target.Y).Execute(),
            Is.EqualTo(expected ? ActionState.Succeeded : ActionState.Failed));
        if (!expected) Assert.That(JToken.DeepEquals(before, State()), Is.True);
    }

    [TestCase(0)]
    [TestCase(1)]
    public void MixedStack_OneUnderfundedMemberRejectsWholeAttack(int lowMoves)
    {
        var (controller, attackers, target) = Arrange("LightInfantry", "Grass", 12, false, true);
        Game.Current.DeselectArmies();
        var low = Game.Current.GetCurrentPlayer().ConscriptArmy(
            ArmyInfo.GetArmyInfo("LightInfantry"), attackers[0].Tile);
        low.MovesRemaining = lowMoves;
        attackers.Add(low);
        Assert.That(new SelectArmyCommand(controller, attackers).Execute(), Is.EqualTo(ActionState.Succeeded));
        var before = State();
        Assert.That(target.CanAttackHere(attackers), Is.False);
        Assert.That(new PrepareForBattleCommand(controller, attackers, target.X, target.Y).Execute(), Is.EqualTo(ActionState.Failed));
        Assert.That(controller.PrepareForBattle(), Is.EqualTo(ActionState.Failed));
        Assert.That(JToken.DeepEquals(before, State()), Is.True);
    }

    [TestCase(0)]
    [TestCase(1)]
    public void PreparedQueuedAttack_RechecksBudgetBeforeAnyBattleMutation(int movesAtExecution)
    {
        var (controller, attackers, target) = Arrange("LightInfantry", "Grass", 2, false, true);
        var attack = new AttackOnceCommand(controller, attackers, target.X, target.Y);
        Assert.That(new PrepareForBattleCommand(controller, attackers, target.X, target.Y).Execute(), Is.EqualTo(ActionState.Succeeded));
        attackers[0].MovesRemaining = movesAtExecution;
        var before = State();
        Assert.That(attack.Execute(), Is.EqualTo(ActionState.Failed));
        Assert.That(attack.LastAttackResult, Is.Null, "Rejected input is not a resolved defeat.");
        Assert.That(JToken.DeepEquals(before, State()), Is.True);
        Assert.Throws<ArgumentException>(() => controller.AttackOnce(attackers, target));
        Assert.That(JToken.DeepEquals(before, State()), Is.True);
    }

    [Test]
    public void DirectPrepare_RejectsOneMoveWithoutChangingSelection()
    {
        var (controller, _, _) = Arrange("LightInfantry", "Grass", 1, false, true);
        var before = State();
        Assert.That(controller.PrepareForBattle(), Is.EqualTo(ActionState.Failed));
        Assert.That(JToken.DeepEquals(before, State()), Is.True);
    }

    private static (ArmyController, List<Army>, Tile) Arrange(
        string type, string terrain, int moves, bool city, bool defended)
    {
        var controller = TestUtilities.CreateArmyController();
        var origin = city ? World.Current.Map[1, 3] : World.Current.Map[2, 2];
        var target = World.Current.Map[2, 3];
        var enemy = Game.Current.Players[1];
        if (city)
        {
            var settlement = City.Create(new CityInfo
            {
                ShortName = "ThresholdCity", DisplayName = "Threshold City", Defense = 3, Income = 20,
                ProductionInfos = new[] { new ProductionInfo
                {
                    ArmyInfoName = "LightInfantry", TurnsToProduce = 1, Upkeep = 4, Moves = 12, Strength = 3
                } }
            });
            World.Current.AddCity(settlement, target);
            enemy.ClaimCity(settlement);
        }
        target.Terrain = MapBuilder.TerrainKinds[terrain];
        Assert.That(origin.HasCity(), Is.False, "Attacker must start outside the hostile city's footprint.");
        Assert.That(origin.IsNeighbor(target), Is.True);
        var attacker = Game.Current.GetCurrentPlayer().ConscriptArmy(ArmyInfo.GetArmyInfo(type), origin);
        attacker.MovesRemaining = moves;
        if (defended) enemy.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), target);
        var attackers = new List<Army> { attacker };
        Assert.That(attacker.Tile, Is.SameAs(origin));
        Assert.That(new SelectArmyCommand(controller, attackers).Execute(), Is.EqualTo(ActionState.Succeeded));
        return (controller, attackers, target);
    }

    private static JObject State()
    {
        var state = JObject.Parse(JsonConvert.SerializeObject(Game.Current.Snapshot(),
            new JsonSerializerSettings { ContractResolver = new JsonContractResolver() }));
        state.Remove("Timestamp");
        return state;
    }
}


