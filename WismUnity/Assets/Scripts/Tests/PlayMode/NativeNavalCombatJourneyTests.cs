using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Assets.Scripts.Managers;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Wism.Client.Commands;
using Wism.Client.Commands.Armies;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.Data;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;

public sealed partial class ArmyUiInputTests
{
    [UnityTest, Timeout(90000)]
    public IEnumerator NavalCombat_MixedCityAssaultRendersAndFightsOnlyPassengers()
    {
        yield return NavalCombatReady();
        var owner = Game.Current.GetCurrentPlayer();
        var rival = Game.Current.Players.First(p => p != owner);
        var target = NavalCombatTarget();
        var city = AddNativeGarrisonCity("NavalAssaultProof", target.X, target.Y, rival);
        city.Defense = 0;
        var origin = World.Current.Map[target.X - 1, target.Y];
        origin.Terrain = MapBuilder.TerrainKinds["Water"];
        var navy = owner.ConscriptArmy(ArmyInfo.GetArmyInfo("Navy"), origin);
        var passenger = owner.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), origin);
        var defender = rival.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), target);
        Assert.That(navy.Tile, Is.SameAs(origin));
        Assert.That(passenger.Tile, Is.SameAs(origin));
        Assert.That(defender.Tile, Is.SameAs(target));
        // Constructed combat strength, not a balance witness. Real combat still rolls and kills.
        passenger.Strength = 9;
        passenger.HitPoints = 100;
        defender.Strength = 1;
        defender.HitPoints = 1;
        navy.MovesRemaining = 0;
        var passengerMoves = passenger.MovesRemaining;
        var navyHp = navy.HitPoints;
        Game.Current.Random = new DeterministicRandom(1990);
        var randomBefore = NavalCombatSnapshot()["Random"].DeepClone();
        var provider = manager.ControllerProvider;
        var commands = provider.CommandController;
        manager.SelectArmies(new List<Army> { navy, passenger });
        yield return NavalCombatTerminal(commands.GetLastCommand(), ActionState.Succeeded);
        unity.InteractiveUI = true;
        manager.WarTime = 0;

        // Stop at a stable queue boundary to inspect the real preparation panel.
        manager.PrepareForBattle(target.X, target.Y);
        var prep = commands.GetLastCommand() as PrepareForBattleCommand;
        Assert.That(prep, Is.Not.Null);
        yield return NavalCombatTerminal(prep, ActionState.Succeeded);
        Assert.That(unity.WarPanel.gameObject.activeSelf, Is.True);
        Assert.That(unity.CurrentAttackers, Is.EqualTo(new[] { passenger }));
        var field = unity.WarPanel.GetType().GetField("attackerPanelObjects",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.That(field, Is.Not.Null);
        var visuals = (Dictionary<Army, GameObject>)field.GetValue(unity.WarPanel);
        Assert.That(visuals.Keys, Is.EqualTo(new[] { passenger }));
        Assert.That(visuals[passenger].activeInHierarchy, Is.True);
        var armyManager = unity.GetComponent<ArmyManager>();
        Assert.That(visuals[passenger].GetComponent<Image>().sprite,
            Is.SameAs(armyManager.FindGameObjectKind(passenger).GetComponent<SpriteRenderer>().sprite));
        Assert.That(Game.Current.GetSelectedArmies(), Is.EqualTo(new[] { passenger }));
        Assert.That(origin.Armies.Contains(navy), Is.True);

        var attack = new AttackOnceCommand(provider.ArmyController, Game.Current.GetSelectedArmies(), target.X, target.Y);
        var complete = new CompleteBattleCommand(provider.ArmyController, attack);
        commands.AddCommand(attack);
        commands.AddCommand(complete);
        yield return NavalCombatTerminal(complete, ActionState.Succeeded);
        Assert.That(attack.Result, Is.EqualTo(ActionState.Succeeded));
        Assert.That(attack.LastAttackResult, Is.EqualTo(AttackResult.AttackerWinsBattle));
        Assert.That(attack.OriginalAttackingArmies, Is.EqualTo(new[] { passenger }));
        Assert.That(prep.Id, Is.LessThan(attack.Id));
        Assert.That(attack.Id, Is.LessThan(complete.Id));
        Assert.That(defender.IsDead, Is.True);
        Assert.That(JToken.DeepEquals(randomBefore, NavalCombatSnapshot()["Random"]), Is.False);
        Assert.That(city.Player, Is.SameAs(owner));
        Assert.That(passenger.Tile, Is.SameAs(target));
        Assert.That(passenger.MovesRemaining, Is.EqualTo(passengerMoves - passenger.GetEffectiveMovementCost(target)));
        Assert.That(navy.Tile, Is.SameAs(origin));
        Assert.That(navy.MovesRemaining, Is.Zero);
        Assert.That(navy.HitPoints, Is.EqualTo(navyHp));
        Assert.That(navy.IsDead, Is.False);
        Assert.That(origin.GetAllArmies(), Is.EqualTo(new[] { navy }));
        Assert.That(target.GetAllArmies(), Is.EqualTo(new[] { passenger }));
        foreach (var army in new[] { navy, passenger })
        {
            Assert.That(owner.GetArmies().Count(a => ReferenceEquals(a, army)), Is.EqualTo(1));
            Assert.That(World.Current.Map.Cast<Tile>().Sum(t => t.GetAllArmies().Count(a => ReferenceEquals(a, army))), Is.EqualTo(1));
        }
        Assert.That(manager.ControllerProvider, Is.SameAs(provider));
        Assert.That(unity.ExecutionMode, Is.EqualTo(ExecutionMode.Running));
        Assert.That(unity.WarPanel.gameObject.activeSelf, Is.False);
    }

    [UnityTest, Timeout(90000)]
    public IEnumerator NavalCombat_NavyOnlyCityPreparationRefusesWithoutFaultOrMutation()
    {
        yield return NavalCombatReady();
        var owner = Game.Current.GetCurrentPlayer();
        var target = NavalCombatTarget();
        AddNativeGarrisonCity("NavalRefusalProof", target.X, target.Y, Game.Current.Players.First(p => p != owner));
        var origin = World.Current.Map[target.X - 1, target.Y];
        origin.Terrain = MapBuilder.TerrainKinds["Water"];
        var navy = owner.ConscriptArmy(ArmyInfo.GetArmyInfo("Navy"), origin);
        Assert.That(navy.Tile, Is.SameAs(origin));
        manager.SelectArmies(new List<Army> { navy });
        yield return NavalCombatTerminal(manager.ControllerProvider.CommandController.GetLastCommand(), ActionState.Succeeded);
        unity.InteractiveUI = true;
        var before = NavalCombatSnapshot();
        manager.PrepareForBattle(target.X, target.Y);
        var prep = manager.ControllerProvider.CommandController.GetLastCommand() as PrepareForBattleCommand;
        Assert.That(prep, Is.Not.Null);
        yield return NavalCombatTerminal(prep, ActionState.Failed);
        Assert.That(JToken.DeepEquals(before, NavalCombatSnapshot()), Is.True);
        Assert.That(unity.WarPanel.gameObject.activeSelf, Is.False);
        Assert.That(unity.ExecutionMode, Is.EqualTo(ExecutionMode.Running));
        manager.DeselectArmies();
        yield return NavalCombatTerminal(manager.ControllerProvider.CommandController.GetLastCommand(), ActionState.Succeeded);
        yield return NavalCombatReady();
        Assert.That(Game.Current.ArmiesSelected(), Is.False);
    }

    private IEnumerator NavalCombatReady()
    {
        yield return WaitFor(() => unity.ExecutionMode == ExecutionMode.Running && input.CanAcceptGameplayInput &&
            !manager.ControllerProvider.CommandController.CommandExists(unity.LastCommandId + 1), State);
    }

    private IEnumerator NavalCombatTerminal(Command command, ActionState expected)
    {
        Assert.That(command, Is.Not.Null);
        yield return WaitFor(() => command.Result != ActionState.NotStarted && command.Result != ActionState.InProgress, State);
        Assert.That(command.Result, Is.EqualTo(expected), command.ToString());
        yield return WaitFor(() => unity.LastCommandId == command.Id &&
            !manager.ControllerProvider.CommandController.CommandExists(command.Id + 1), State);
    }

    private static Tile NavalCombatTarget()
    {
        var map = World.Current.Map;
        return map.Cast<Tile>().First(t => t.X > 1 && t.Y > 1 && t.X < map.GetLength(0) - 2 &&
            new[] { t, map[t.X + 1, t.Y], map[t.X, t.Y - 1], map[t.X + 1, t.Y - 1], map[t.X - 1, t.Y] }
                .All(cell => !cell.HasCity() && !cell.HasLocation() && cell.GetAllArmies().Count == 0));
    }

    private static JObject NavalCombatSnapshot()
    {
        var snapshot = JObject.FromObject(Game.Current.Snapshot());
        snapshot.Remove("Timestamp");
        return snapshot;
    }
}
