using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Assets.Scripts.Managers;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Wism.Client.Commands.Armies;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules.Infos;

public sealed partial class ArmyUiInputTests
{
    [UnityTest]
    public IEnumerator NeutralCombat_AiDefended_ObservedResolvesSilently()
        => RunNativeNeutralCombat(true, true, false, false, true, false);

    [UnityTest]
    public IEnumerator NeutralCombat_AiDefended_OptionOffResolvesSilently()
        => RunNativeNeutralCombat(true, true, false, false, false, false);

    [UnityTest]
    public IEnumerator NeutralCombat_AiEmpty_ObservedCapturesSilently()
        => RunNativeNeutralCombat(true, false, false, false, true, false);

    [UnityTest]
    public IEnumerator NeutralCombat_HumanDefended_OptionOffStillPresents()
        => RunNativeNeutralCombat(true, true, true, false, false, true);

    [UnityTest]
    public IEnumerator NeutralCombat_HumanEmpty_OptionOffStillPresents()
        => RunNativeNeutralCombat(true, false, true, false, false, true);

    [UnityTest]
    public IEnumerator NeutralCombat_AiEnemy_ObservedStillPresents()
        => RunNativeNeutralCombat(false, true, false, false, true, true);

    [UnityTest]
    public IEnumerator NeutralCombat_AiEnemy_OptionOffStillSilent()
        => RunNativeNeutralCombat(false, true, false, false, false, false);

    [UnityTest]
    public IEnumerator NeutralCombat_AiHumanEnemy_OptionOffStillPresents()
        => RunNativeNeutralCombat(false, true, false, true, false, true);

    private IEnumerator RunNativeNeutralCombat(bool neutral, bool defended, bool humanAttacker,
        bool humanDefender, bool showAiCombat, bool expectPresentation)
    {
        yield return new Assets.Tests.PlayMode.WaitForLastCommand(manager.ControllerProvider);
        var commands = manager.ControllerProvider.CommandController;
        Assert.That(commands.CommandExists(unity.LastCommandId + 1), Is.False);
        Assert.That(unity.ExecutionMode, Is.EqualTo(ExecutionMode.Running));
        unity.enabled = false;
        input.enabled = false;
        var attacker = Game.Current.GetCurrentPlayer();
        var enemy = Game.Current.Players.Single(player => player != attacker);
        var originalHuman = attacker.IsHuman;
        var originalEnemyHuman = enemy.IsHuman;
        var originalInteractive = unity.InteractiveUI;
        var originalShow = unity.ShowAiCombat;
        var originalStandard = manager.StandardTime;
        var originalWar = manager.WarTime;
        var originalStep = Time.fixedDeltaTime;
        try
        {
            var city = neutral
                ? World.Current.GetCities().Single(value => value.Clan.ShortName == "Neutral")
                : enemy.Capitol;
            var originalOwner = city.Player;
            Assert.That(originalOwner, Is.Not.SameAs(attacker));
            Army defender;
            if (neutral)
            {
                // The scene supplies a real neutral guard, outside the turn-player rosters.
                defender = city.MusterArmies().Single();
                Assert.That(defender.Clan.ShortName, Is.EqualTo("Neutral"));
                Assert.That(Game.Current.Players.Contains(defender.Player), Is.False);
                if (!defended) defender.Kill();
            }
            else
            {
                Assert.That(city.MusterArmies(), Is.Empty);
                defender = enemy.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), city.Tile);
                Assert.That(defender.Tile, Is.SameAs(city.Tile));
            }
            Assert.That(city.MusterArmies().Count, Is.EqualTo(defended ? 1 : 0));
            var info = ArmyInfo.GetArmyInfo("LightInfantry");
            var origin = World.Current.Map.Cast<Tile>().First(tile =>
                Math.Abs(tile.X - city.X) + Math.Abs(tile.Y - city.Y) == 1 &&
                !tile.HasCity() && !tile.HasArmies() && tile.CanTraverseHere(attacker.Clan, info));
            var army = attacker.ConscriptArmy(info, origin);
            Assert.That(army.Tile, Is.SameAs(origin));
            army.MovesRemaining = 8;
            Game.Current.SelectArmies(new List<Army> { army });
            Assert.That(Game.Current.GetSelectedArmies(), Is.EqualTo(new[] { army }));
            Assert.That(city.Tile.CanAttackHere(new List<Army> { army }), Is.True);
            var entryCost = army.GetEffectiveMovementCost(city.Tile);
            attacker.IsHuman = humanAttacker;
            enemy.IsHuman = humanDefender;
            unity.InteractiveUI = true;
            unity.ShowAiCombat = showAiCombat;
            manager.StandardTime = 0.02f;
            manager.WarTime = 0.1f;
            input.SetInputMode(humanAttacker ? InputMode.Game : InputMode.AITurn);
            var warScene = UnityUtilities.GameObjectHardFind("War!");
            var notification = GameObject.FindGameObjectWithTag("NotificationBox")
                .GetComponent<Assets.Scripts.UI.NotificationBox>();
            var message = notification.GetComponent<Text>();
            notification.ClearNotification();
            Assert.That(warScene.activeSelf, Is.False);
            Assert.That(unity.WarPanel.gameObject.activeSelf, Is.False);
            var initial = NeutralCombatSnapshot();
            var beforeId = unity.LastCommandId;
            manager.AttackWithSelectedArmies(city.X, city.Y);
            var queued = commands.GetCommandsAfterId(beforeId).ToArray();
            Assert.That(queued.Select(command => command.GetType()), Is.EqualTo(new[]
                { typeof(PrepareForBattleCommand), typeof(AttackOnceCommand), typeof(CompleteBattleCommand) }));
            Assert.That(queued.Select(command => command.Id), Is.EqualTo(new[]
                { beforeId + 1, beforeId + 2, beforeId + 3 }));
            var prepare = (PrepareForBattleCommand)queued[0];
            var attack = (AttackOnceCommand)queued[1];
            var complete = (CompleteBattleCommand)queued[2];
            bool sawWarning = false, sawPanel = false, sawCasualty = false, sawMessage = false;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var steps = 0;
            while (unity.LastCommandId < complete.Id)
            {
                Assert.That(watch.Elapsed.TotalSeconds, Is.LessThan(25), "Native queue did not finish.");
                Assert.That(++steps, Is.LessThan(20000));
                Assert.That(commands.CommandExists(unity.LastCommandId + 1), Is.True);
                // Real scene processors and queue advancement; never tick an empty AI queue.
                unity.FixedUpdate();
                sawWarning |= warScene.activeSelf;
                sawPanel |= unity.WarPanel.gameObject.activeSelf;
                sawCasualty |= BattleClones(unity.WarPanel.KilledPrefab) > 0;
                sawMessage |= !string.IsNullOrEmpty(message.text);
                if (prepare.Result == ActionState.NotStarted)
                    Assert.That(JToken.DeepEquals(NeutralCombatSnapshot(), initial), Is.True,
                        "The opening presentation must not execute combat or consume RNG.");
                if (unity.LastCommandId < complete.Id) yield return null;
            }
            Assert.That(unity.LastCommandId, Is.EqualTo(complete.Id));
            Assert.That(prepare.Result, Is.EqualTo(ActionState.Succeeded));
            Assert.That(attack.LastAttackResult, Is.Not.Null);
            Assert.That(attack.Result, Is.EqualTo(ActionState.Succeeded).Or.EqualTo(ActionState.Failed));
            var won = attack.Result == ActionState.Succeeded;
            Assert.That(complete.Result, Is.EqualTo(won ? ActionState.Succeeded : ActionState.Failed));
            Assert.That(army.IsDead, Is.EqualTo(!won));
            if (defended)
            {
                Assert.That(defender.IsDead, Is.EqualTo(won));
                Assert.That(JToken.DeepEquals(initial["Random"], NeutralCombatSnapshot()["Random"]), Is.False,
                    "A defended battle must actually consume combat RNG.");
            }
            else Assert.That(won, Is.True);
            Assert.That(city.Player, Is.SameAs(won ? attacker : originalOwner));
            if (won)
            {
                Assert.That(army.Tile, Is.SameAs(city.Tile));
                Assert.That(army.MovesRemaining, Is.EqualTo(8 - entryCost));
                Assert.That(city.Tile.GetAllArmies().Contains(army), Is.True);
            }
            var final = NeutralCombatSnapshot();
            TestContext.WriteLine("NEUTRAL_COMBAT " + JsonConvert.SerializeObject(new
            {
                neutral, defended, humanAttacker, humanDefender, showAiCombat,
                prepare = prepare.Result.ToString(), attack = attack.Result.ToString(),
                complete = complete.Result.ToString(), won,
                initialStateSha256 = NeutralCombatDigest(initial), finalStateSha256 = NeutralCombatDigest(final),
                initialRandom = initial["Random"], finalRandom = final["Random"]
            }));
            // Check presentation last so a baseline symptom failure still retains actual combat evidence.
            Assert.That(sawWarning, Is.EqualTo(expectPresentation));
            Assert.That(sawPanel, Is.EqualTo(expectPresentation));
            Assert.That(sawCasualty, Is.EqualTo(expectPresentation && defended));
            Assert.That(warScene.activeSelf, Is.False);
            Assert.That(unity.WarPanel.gameObject.activeSelf, Is.False);
            if (!expectPresentation)
            {
                Assert.That(sawMessage, Is.False, "No neutral AI warning or outcome notification.");
                Assert.That(message.text, Is.Empty);
                Assert.That(input.InputMode, Is.EqualTo(InputMode.AITurn));
            }
            else
            {
                var winner = won ? attacker : (neutral ? defender.Player : enemy);
                var loser = won ? (neutral ? originalOwner : enemy) : attacker;
                var outcome = winner.IsHuman ? "You are victorious!" : loser.IsHuman
                    ? "You have been defeated." : winner.Clan.DisplayName + " won the battle.";
                Assert.That(message.text, Is.EqualTo(outcome));
            }
        }
        finally
        {
            attacker.IsHuman = originalHuman;
            enemy.IsHuman = originalEnemyHuman;
            unity.InteractiveUI = originalInteractive;
            unity.ShowAiCombat = originalShow;
            manager.StandardTime = originalStandard;
            manager.WarTime = originalWar;
            Time.fixedDeltaTime = originalStep;
            // Keep the autonomous driver/input disabled until the existing scene teardown unloads them.
        }
    }

    private static JObject NeutralCombatSnapshot()
    {
        var value = JObject.FromObject(Game.Current.Snapshot());
        value.Remove("Timestamp");
        Assert.That(value["Random"], Is.Not.Null);
        return value;
    }

    private static string NeutralCombatDigest(JObject value)
    {
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value.ToString(Formatting.None))))
                .Replace("-", string.Empty);
    }
}
