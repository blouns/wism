using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Assets.Scripts.CommandProcessors;
using Assets.Scripts.Managers;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Wism.Client.Commands.Armies;
using Wism.Client.Commands.Players;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.MapObjects;

public sealed partial class ArmyUiInputTests
{
    [TestCase(1)]
    [TestCase(7)]
    [TestCase(8)]
    [TestCase(9)]
    [TestCase(11)]
    [TestCase(16)]
    [TestCase(32)]
    public void BattleFormation_RowsStayCenteredAndSeparate(int count)
    {
        var panel = new Vector2(25, 15);
        int rows = (count + 7) / 8;
        var used = new List<Rect>();
        for (int i = 0; i < count; i++)
        {
            var slot = Assets.Scripts.UI.WarPanel.FormationSlot(panel, count, i, false, rows);
            var other = Assets.Scripts.UI.WarPanel.FormationSlot(panel, count, i, true, rows);
            Assert.That(slot.center.y, Is.EqualTo(-other.center.y).Within(0.001f));
            Assert.That(slot.size, Is.EqualTo(other.size));
            Assert.That(slot.yMin, Is.GreaterThan(0f));
            Assert.That(slot.yMax, Is.LessThan(panel.y * 0.45f));
            Assert.That(Mathf.Abs(slot.center.x) + slot.width / 2f, Is.LessThan(panel.x * 0.45f));
            Assert.That(used.Any(previous => previous.Overlaps(slot)), Is.False);
            used.Add(slot);
            if (i % 8 == 7 || i == count - 1)
                Assert.That(used[i - i % 8].center.x + slot.center.x, Is.EqualTo(0f).Within(.001f));
        }
    }

    [Test]
    public void MapSprite_FlyerAboveSentriesWithoutChangingBattleOrder()
    {
        var player = Game.Current.GetCurrentPlayer();
        var tile = hero.Tile;
        Army Add(string kind) => player.ConscriptArmy(Wism.Client.Modules.Infos.ArmyInfo.GetArmyInfo(kind), tile);
        var archer = Add("ElvenArchers");
        archer.Defend();
        var flyer = Add("Pegasus");
        var stack = new List<Army> { archer, flyer };
        Assert.That(ArmyManager.TopVisibleArmy(stack), Is.SameAs(flyer));
        Assert.That(stack, Is.EqualTo(new Army[] { archer, flyer }));
        Assert.That(ArmyManager.TopVisibleArmy(new Army[] { flyer, archer }), Is.SameAs(flyer));
        Assert.That(ArmyManager.TopVisibleArmy(new Army[] { archer, flyer, hero }), Is.SameAs(hero));
        Assert.That(ArmyManager.TopVisibleArmy(new Army[] { archer }), Is.SameAs(archer));
        Assert.That(archer.IsDefending, Is.True);
    }

    [UnityTest]
    public IEnumerator TurnAnnouncement_HumanClickDismissesWithoutIssuingMapOrder()
    {
        var endingPlayer = Game.Current.GetCurrentPlayer();
        var enteringPlayer = Game.Current.GetNextPlayer();
        var notification = GameObject.FindGameObjectWithTag("NotificationBox").GetComponent<Text>();
        unity.InteractiveUI = true;
        manager.EndTurn();
        yield return WaitFor(() => input.InputMode == InputMode.WaitForKey &&
            notification.text.Contains("your turn is starting"));
        Assert.That(Game.Current.GetCurrentPlayer(), Is.SameAs(enteringPlayer));
        Assert.That(Game.Current.GetCurrentPlayer(), Is.Not.SameAs(endingPlayer));
        var announcement = notification.text;
        var priorPressFrame = input.LastPrimaryActionFrame;
        yield return new WaitForSecondsRealtime(Assets.Scripts.UI.NotificationBox.DefaultInterval + 0.1f);
        Assert.That(notification.text, Is.EqualTo(announcement));
        Assert.That(Game.Current.GameState, Is.EqualTo(GameState.StartingTurn));
        yield return Click(ScreenPoint(enteringPlayer.Capitol.Tile));
        yield return WaitFor(() => input.InputMode != InputMode.WaitForKey && notification.text != announcement);
        Assert.That(input.LastPrimaryActionFrame, Is.EqualTo(priorPressFrame));
    }

    [UnityTest]
    public IEnumerator TurnAnnouncement_AiDismissesAutomatically()
    {
        yield return VerifyTimedTurnAnnouncement(false);
    }

    [UnityTest]
    public IEnumerator TurnAnnouncement_EliminationShowsOnceAtStartOfTurn()
    {
        yield return VerifyTimedTurnAnnouncement(true);
    }

    [UnityTest]
    public IEnumerator CampaignSave_NewSceneDefersArmyDrawingUntilLoadCompletes()
    {
        var armies = unity.GetComponent<ArmyManager>();
        var loading = typeof(UnityManager).GetProperty(nameof(UnityManager.AwaitingInitialLoad));
        Assert.That(Game.Current.GetCurrentPlayer().GetArmies(), Is.Not.Empty);
        armies.Reset();
        loading.SetValue(unity, true);
        try
        {
            armies.FixedUpdate();
            Assert.That(armies.ArmyDictionary, Is.Empty);
        }
        finally
        {
            loading.SetValue(unity, false);
        }
        armies.FixedUpdate();
        Assert.That(armies.ArmyDictionary, Is.Not.Empty);
        yield return null;
    }

    [UnityTest]
    public IEnumerator TurnAnnouncement_OnlyUnobservedAiUsesShorterPlayback()
    {
        unity.enabled = false;
        unity.InteractiveUI = true;
        var player = Game.Current.GetCurrentPlayer();
        manager.StandardTime = 0.25f;
        manager.WarTime = 1f;
        foreach (var human in new[] { false, true })
        foreach (var movement in new[] { false, true })
        foreach (var combat in new[] { false, true })
        {
            player.IsHuman = human;
            unity.ObserveAiMovement = movement;
            unity.ShowAiCombat = combat;
            unity.SetTime(manager.WarTime);
            Assert.That(Time.fixedDeltaTime, Is.EqualTo(manager.WarTime).Within(0.001f));
            unity.SetTime(manager.StandardTime);
            var expected = human || movement || combat ? manager.StandardTime : 0.05f;
            Assert.That(Time.fixedDeltaTime, Is.EqualTo(expected).Within(0.001f));
        }
        yield return null;
    }

    private IEnumerator VerifyTimedTurnAnnouncement(bool eliminated)
    {
        unity.enabled = false;
        unity.InteractiveUI = true;
        var player = Game.Current.GetCurrentPlayer();
        player.IsHuman = false;
        if (eliminated)
        {
            Game.Current.DeselectArmies();
            foreach (var city in player.GetCities().ToArray())
                player.RazeCity(city);
            Assert.That(player.IsDead, Is.False);
        }

        input.SetInputMode(InputMode.AITurn);
        var processor = new StartTurnProcessor(manager.LoggerFactory, unity);
        var command = new StartTurnCommand(manager.ControllerProvider.GameController, player);
        var notification = GameObject.FindGameObjectWithTag("NotificationBox").GetComponent<Text>();
        var result = processor.Execute(command);
        Assert.That(result, Is.EqualTo(ActionState.InProgress));
        Assert.That(notification.text, Does.Contain(eliminated ? "the war is over" : "your turn is starting"));
        Assert.That(player.IsDead, Is.EqualTo(eliminated));
        Assert.That(input.InputMode, Is.EqualTo(InputMode.AITurn));

        yield return new WaitForSecondsRealtime(0.1f);
        Assert.That(processor.Execute(command), Is.EqualTo(ActionState.InProgress));
        yield return WaitFor(() =>
        {
            if (result == ActionState.InProgress) result = processor.Execute(command);
            return result != ActionState.InProgress;
        });
        Assert.That(result, Is.EqualTo(ActionState.Succeeded));
        Assert.That(processor.Execute(command), Is.EqualTo(ActionState.Succeeded),
            "A completed turn must not announce or start again.");
        Assert.That(notification.text, Is.Empty);
        Assert.That(player.IsDead, Is.EqualTo(eliminated));
    }

    [UnityTest]
    public IEnumerator BattlePresentation_AiVsAi_ShowsWarningArmiesAndCasualty()
        => ExerciseBattlePresentation(false, false, true, true);

    [UnityTest]
    public IEnumerator BattlePresentation_AiVsHuman_PreservesSequence()
        => ExerciseBattlePresentation(false, true, true, true);

    [UnityTest]
    public IEnumerator BattlePresentation_HumanVsAi_PreservesSequence()
        => ExerciseBattlePresentation(true, false, true, true);

    [UnityTest]
    public IEnumerator BattlePresentation_HumanAttackerLossShowsDefeat()
        => ExerciseBattlePresentation(true, false, true, true, defenderWins: true);

    [UnityTest]
    public IEnumerator BattlePresentation_HumanDefenseWinShowsVictory()
        => ExerciseBattlePresentation(false, true, true, true, defenderWins: true);

    [UnityTest]
    public IEnumerator BattlePresentation_NoninteractiveAiVsAi_ResolvesSilently()
        => ExerciseBattlePresentation(false, false, false, true);

    [UnityTest]
    public IEnumerator BattlePresentation_NoninteractiveHumanVsAi_ResolvesSilently()
        => ExerciseBattlePresentation(true, false, false, true);

    [UnityTest]
    public IEnumerator BattlePresentation_AiCapturesEmptyCity_CleansUpWithoutCasualty()
        => ExerciseBattlePresentation(false, false, true, false);

    [UnityTest]
    public IEnumerator BattlePresentation_OptionOff_SkipsAiVsAi()
        => ExerciseBattlePresentation(false, false, true, true, false);

    [UnityTest]
    public IEnumerator BattlePresentation_OptionOff_StillShowsAiVsHuman()
        => ExerciseBattlePresentation(false, true, true, true, false);

    [UnityTest]
    public IEnumerator BattlePresentation_OptionOff_StillShowsHumanVsAi()
        => ExerciseBattlePresentation(true, false, true, true, false);

    [UnityTest]
    public IEnumerator BattlePresentation_OptionSurvivesSaveLoadAndOldSavesDefaultOn()
    {
        Assert.That(unity.ShowAiCombat, Is.True);
        Assert.That(new Assets.Scripts.UnityGame.Persistance.Entities.UnityNewGameEntity().ShowAiCombat, Is.True);
        var oldSnapshot = PersistanceManager.GetLastSnapshot();
        var filename = "battle-setting-proof-" + System.Guid.NewGuid().ToString("N") + ".json";
        var path = System.IO.Path.Combine(PersistanceManager.SaveDirectory, filename);
        PlayModeSaveIsolation.AssertOutsideUserData(PersistanceManager.SaveDirectory);
        // Saves need the real committed-human-idle permit; preference changes and file reads keep it.
        yield return SavePermitTestWait.Until(unity, "Battle presentation setting save");
        try
        {
            PersistanceManager.Save(filename, "Legacy combat setting", unity);
            var legacy = Wism.Client.Data.SaveFileFormat.Read(System.IO.File.ReadAllText(path));
            legacy.Remove("SaveFormat");
            ((Newtonsoft.Json.Linq.JObject)legacy["WismGameEntity"]).Remove("HeroRecruitment");
            legacy.Remove("ShowAiCombat");
            System.IO.File.WriteAllText(path, legacy.ToString());
            Assert.That(PersistanceManager.LoadEntities(path, unity).ShowAiCombat, Is.True);
            foreach (var enabled in new[] { false, true })
            {
                unity.ShowAiCombat = enabled;
                PersistanceManager.Save(filename, "Combat setting", unity);
                PersistanceManager.LoadEntities(path, unity);
                unity.ShowAiCombat = !enabled;
                typeof(PersistanceManager).GetMethod("LoadLastSnapshot", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
                    .Invoke(null, new object[] { unity });
                Assert.That(unity.ShowAiCombat, Is.EqualTo(enabled));
            }
        }
        finally
        {
            if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            typeof(PersistanceManager).GetMethod("SetLastSnapshot", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
                .Invoke(null, new object[] { oldSnapshot });
        }
        yield return null;
    }

    private IEnumerator ExerciseBattlePresentation(bool humanAttacker, bool humanDefender,
        bool interactive, bool defended, bool showAiCombat = true, bool defenderWins = false)
    {
        var attacker = hero.Player;
        var defender = Game.Current.Players[1];
        var city = defender.Capitol;
        Hero defendingHero = null;
        if (defended)
        {
            defender.HireHero(city.Tile);
            defendingHero = defender.GetArmies().OfType<Hero>().First();
            defendingHero.Strength = defenderWins ? 9 : 1;
        }
        hero.Strength = defenderWins ? 1 : 9;
        city.Defense = 0;
        manager.SelectArmies(new List<Army> { hero });
        yield return WaitFor(() => Game.Current.ArmiesSelected());
        manager.MoveSelectedArmies(city.X - 1, city.Y);
        yield return new Assets.Tests.PlayMode.WaitForLastCommand(manager.ControllerProvider);

        // Drive the real processors explicitly so autonomous planning cannot consume the fixture.
        unity.enabled = false;
        input.enabled = false;
        attacker.IsHuman = humanAttacker;
        defender.IsHuman = humanDefender;
        unity.InteractiveUI = interactive;
        unity.ShowAiCombat = showAiCombat;
        var shouldPresent = interactive && (showAiCombat || humanAttacker || humanDefender);
        manager.WarTime = 0.1f;
        var warScene = UnityUtilities.GameObjectHardFind("War!");
        var notification = GameObject.FindGameObjectWithTag("NotificationBox")
            .GetComponent<Assets.Scripts.UI.NotificationBox>();
        var notificationText = notification.GetComponent<Text>();
        notification.ClearNotification();
        var armyController = manager.ControllerProvider.ArmyController;
        var armies = Game.Current.GetSelectedArmies();
        var prepare = new PrepareForBattleCommand(armyController, armies, city.X, city.Y);
        var attack = new AttackOnceCommand(armyController, armies, city.X, city.Y);
        var complete = new CompleteBattleCommand(armyController, attack);
        var prepareProcessor = new PrepareForBattleProcessor(manager.LoggerFactory, unity);
        var battleProcessor = new BattleProcessor(manager.LoggerFactory, unity);
        var completeProcessor = (Wism.Client.CommandProcessors.ICommandProcessor)System.Activator.CreateInstance(
            typeof(PrepareForBattleProcessor).Assembly.GetType("Assets.Scripts.CommandProcessors.CompleteBattleProcessor"),
            manager.LoggerFactory, unity);
        var before = State();
        var originalStep = Time.fixedDeltaTime;
        var camera = Camera.main;
        var follow = camera.GetComponent<CameraFollow>();
        var attackerPosition = unity.WorldTilemap.ConvertGameToUnityVector(hero.X, hero.Y);
        follow.target = null;
        follow.SetCameraTarget(attackerPosition + new Vector3(-3f, 0f, 0f));
        try
        {
            Assert.That(unity.WarPanel.gameObject.activeSelf, Is.False);
            var result = prepareProcessor.Execute(prepare);
            if (shouldPresent)
            {
                Assert.That(result, Is.EqualTo(ActionState.InProgress), "The warning must precede combat.");
                Assert.That(State(), Is.EqualTo(before), "Presentation must not resolve combat early.");
                var notifiedPlayer = defended ? defender : attacker;
                Assert.That(notificationText.text, Is.EqualTo($"{notifiedPlayer.Clan.DisplayName}, you are being attacked!"));
                Assert.That(warScene.activeSelf, Is.True);
                Assert.That(unity.WarPanel.gameObject.activeSelf, Is.False);
                yield return WaitFor(() =>
                {
                    if (result == ActionState.InProgress) result = prepareProcessor.Execute(prepare);
                    return result != ActionState.InProgress;
                });
                Assert.That(unity.WarPanel.gameObject.activeSelf, Is.True);
                if (humanAttacker || unity.ObserveAiMovement)
                    Assert.That(Vector2.Distance(camera.WorldToViewportPoint(attackerPosition),
                        new Vector2(0.5f, 0.5f)), Is.LessThan(0.01f), "Frame the attacker before showing the battle panel.");
                Assert.That(BattleClones(unity.WarPanel.AttackerPrefab), Is.EqualTo(1));
                Assert.That(BattleClones(unity.WarPanel.DefenderPrefab), Is.EqualTo(defended ? 1 : 0));
            }
            else
            {
                Assert.That(notificationText.text, Is.Empty);
                Assert.That(warScene.activeSelf, Is.False);
                Assert.That(unity.WarPanel.gameObject.activeSelf, Is.False);
            }
            Assert.That(result, Is.EqualTo(ActionState.Succeeded));
            Assert.That(input.InputMode, Is.EqualTo(humanAttacker ? InputMode.Game : InputMode.AITurn));
            if (defenderWins) Game.Current.Random = new DefenderVictoryRolls();
            var expectedResult = defenderWins ? ActionState.Failed : ActionState.Succeeded;
            Assert.That(battleProcessor.Execute(attack), Is.EqualTo(expectedResult));
            Assert.That(hero.IsDead, Is.EqualTo(defenderWins));
            if (defended) Assert.That(defendingHero.IsDead, Is.EqualTo(!defenderWins));
            Assert.That(BattleClones(unity.WarPanel.KilledPrefab), Is.EqualTo(shouldPresent && defended ? 1 : 0));
            Assert.That(completeProcessor.Execute(complete), Is.EqualTo(expectedResult));
            Assert.That(city.Player, Is.SameAs(defenderWins ? defender : attacker));
            var winner = defenderWins ? defender : attacker;
            var loser = defenderWins ? attacker : defender;
            var expectedOutcome = winner.IsHuman ? "You are victorious!" :
                loser.IsHuman ? "You have been defeated." : winner.Clan.DisplayName + " won the battle.";
            Assert.That(notificationText.text, Is.EqualTo(shouldPresent ? expectedOutcome : string.Empty));
            Assert.That(unity.WarPanel.gameObject.activeSelf, Is.False);
            Assert.That(warScene.activeSelf, Is.False);
            if (!humanAttacker) Assert.That(input.InputMode, Is.EqualTo(InputMode.AITurn));
            yield return new WaitForSecondsRealtime(0.15f);
            Assert.That(BattleClones(unity.WarPanel.AttackerPrefab), Is.Zero);
            Assert.That(BattleClones(unity.WarPanel.DefenderPrefab), Is.Zero);
            Assert.That(BattleClones(unity.WarPanel.KilledPrefab), Is.Zero);
        }
        finally
        {
            attacker.IsHuman = defender.IsHuman = true;
            unity.InteractiveUI = false;
            Time.fixedDeltaTime = originalStep;
        }
    }

    [UnityTest]
    public IEnumerator BattlePresentation_MarksActualCasualtyInsteadOfFirstDisplayedDefender()
    {
        var defender = Game.Current.Players[1];
        var city = defender.Capitol;
        var infantry = defender.ConscriptArmy(
            Wism.Client.Modules.ModFactory.FindArmyInfo("LightInfantry"), city.Tile);
        var undead = defender.ConscriptArmy(
            Wism.Client.Modules.ModFactory.FindArmyInfo("Undead"), city.Tile);
        var panel = unity.WarPanel;
        manager.WarTime = 10;
        panel.Initialize(new List<Army> { hero }, new List<Army> { undead, infantry }, city.Tile);
        try
        {
            var defenders = panel.GetComponentsInChildren<Image>(true)
                .Where(image => image.gameObject.name == panel.DefenderPrefab.name + "(Clone)").ToArray();
            Assert.That(defenders, Has.Length.EqualTo(2));

            panel.UpdateBattle();
            Assert.That(BattleClones(panel.KilledPrefab), Is.Zero, "A living roster has no casualties.");

            undead.Kill();
            panel.UpdateBattle();
            var marker = panel.GetComponentsInChildren<Image>(true)
                .Single(image => image.gameObject.name == panel.KilledPrefab.name + "(Clone)");
            Assert.That(marker.transform.position, Is.EqualTo(defenders[1].transform.position));
            Assert.That(infantry.IsDead, Is.False);

            panel.UpdateBattle();
            Assert.That(BattleClones(panel.KilledPrefab), Is.EqualTo(1), "A casualty is shown only once.");
        }
        finally
        {
            panel.Teardown();
        }
        yield return null;
    }

    [UnityTest]
    public IEnumerator BattlePresentation_QueuedCastleCapture() => QueuedCastle(false);

    [UnityTest]
    public IEnumerator BattlePresentation_QueuedCastleRepulse() => QueuedCastle(true);

    private IEnumerator QueuedCastle(bool repulsed)
    {
        var attacker = hero.Player;
        var defender = Game.Current.Players[1];
        var city = defender.Capitol;
        var info = Wism.Client.Modules.ModFactory.FindArmyInfo("LightInfantry");
        var first = defender.ConscriptArmy(info, city.Tile);
        var second = defender.ConscriptArmy(info, city.Tile);
        first.Strength = 2;
        second.Strength = 5;
        city.Defense = 0;
        hero.Strength = 9;
        manager.SelectArmies(new List<Army> { hero });
        yield return WaitFor(() => Game.Current.ArmiesSelected());
        manager.MoveSelectedArmies(city.X - 1, city.Y);
        yield return new Assets.Tests.PlayMode.WaitForLastCommand(manager.ControllerProvider);

        var oldStep = Time.fixedDeltaTime;
        var random = Game.Current.Random;
        unity.enabled = input.enabled = false;
        try
        {
            unity.InteractiveUI = true;
            manager.WarTime = 0.2f;
            var panel = unity.WarPanel;
            var before = unity.LastCommandId;
            manager.AttackWithSelectedArmies(city.X, city.Y);
            var queue = manager.ControllerProvider.CommandController.GetCommandsAfterId(before).ToArray();
            Assert.That(queue.Select(c => c.GetType()), Is.EqualTo(new[]
                { typeof(PrepareForBattleCommand), typeof(AttackOnceCommand), typeof(CompleteBattleCommand) }));
            var attack = (AttackOnceCommand)queue[1];
            var complete = (CompleteBattleCommand)queue[2];
            bool prepared = false, sawFirstDeath = false, sawLastDeath = false;
            Vector3 left = default, right = default, attackerPosition = default;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (unity.LastCommandId < complete.Id)
            {
                Assert.That(watch.Elapsed.TotalSeconds, Is.LessThan(25));
                unity.FixedUpdate();
                if (!prepared && panel.gameObject.activeSelf)
                {
                    var images = panel.GetComponentsInChildren<Image>(true);
                    var defenders = images.Where(i => i.name == panel.DefenderPrefab.name + "(Clone)").ToArray();
                    Assert.That(defenders, Has.Length.EqualTo(2));
                    left = defenders[0].transform.position;
                    right = defenders[1].transform.position;
                    attackerPosition = images.Single(i => i.name == panel.AttackerPrefab.name + "(Clone)").transform.position;
                    Assert.That(right, Is.Not.EqualTo(left));
                    // Force a different combat order after the display order is fixed.
                    first.Strength = 7;
                    second.Strength = 1;
                    Game.Current.Random = new DefenderVictoryRolls(false);
                    prepared = true;
                }
                if (prepared && panel.gameObject.activeSelf)
                {
                    var markers = panel.GetComponentsInChildren<Image>(true)
                        .Where(i => i.name == panel.KilledPrefab.name + "(Clone)").Select(i => i.transform.position).ToArray();
                    if (!second.IsDead) Assert.That(markers, Is.Empty);
                    else if (!sawFirstDeath)
                    {
                        Assert.That(first.IsDead || hero.IsDead, Is.False);
                        Assert.That(markers, Is.EqualTo(new[] { right }));
                        sawFirstDeath = true;
                        Game.Current.Random = new DefenderVictoryRolls(repulsed);
                    }
                    else if (!sawLastDeath && (hero.IsDead || first.IsDead))
                    {
                        Assert.That(markers, Has.Member(repulsed ? attackerPosition : left));
                        Assert.That(markers, Has.No.Member(repulsed ? left : attackerPosition));
                        sawLastDeath = true;
                    }
                }
                if (unity.LastCommandId < complete.Id) yield return null;
            }
            Assert.That(sawFirstDeath && sawLastDeath, Is.True);
            Assert.That(second.IsDead, Is.True);
            Assert.That(first.IsDead, Is.EqualTo(!repulsed));
            Assert.That(hero.IsDead, Is.EqualTo(repulsed));
            Assert.That(attack.Result, Is.EqualTo(repulsed ? ActionState.Failed : ActionState.Succeeded));
            Assert.That(complete.Result, Is.EqualTo(attack.Result));
            Assert.That(city.Player, Is.SameAs(repulsed ? defender : attacker));
        }
        finally
        {
            Game.Current.Random = random;
            Time.fixedDeltaTime = oldStep;
            unity.InteractiveUI = false;
            unity.enabled = input.enabled = true;
        }
    }

    private sealed class DefenderVictoryRolls : System.Random
    {
        private bool attackerRoll;

        public DefenderVictoryRolls(bool defenderWins = true) => attackerRoll = defenderWins;

        public override int Next(int minValue, int maxValue)
        {
            var roll = this.attackerRoll ? minValue : maxValue - 1;
            this.attackerRoll = !this.attackerRoll;
            return roll;
        }
    }

    private int BattleClones(GameObject prefab) => unity.WarPanel.GetComponentsInChildren<Image>(true)
        .Count(image => image.gameObject != prefab && image.gameObject.name == prefab.name + "(Clone)");
}
