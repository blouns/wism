using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using Assets.Scripts.CommandProcessors;
using Assets.Scripts.Managers;
using Assets.Scripts.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Wism.Client.Commands.Games;
using Wism.Client.Commands.Players;
using Wism.Client.Controllers;
using Wism.Client.Core;

public sealed partial class ArmyUiInputTests
{
    [UnityTest, Timeout(90000)]
    public IEnumerator HumanDefeat_TerminalComputerConquest_InspectsWithoutPeaceArt()
        => RunTerminalHumanLoss(true);

    private IEnumerator RunTerminalHumanLoss(bool capture)
    {
        var human = Game.Current.GetCurrentPlayer();
        var computer = Game.Current.Players.Single(player => player != human);
        computer.IsHuman = false;
        PrepareNativeDefeat(human);
        var survivor = computer.ConscriptArmy(
            Wism.Client.Modules.Infos.ArmyInfo.GetArmyInfo("HeavyInfantry"), computer.GetCities().First().Tile);
        Assert.That(survivor, Is.Not.Null);
        var armyManager = unity.GetComponent<ArmyManager>();
        armyManager.DrawArmyGameObjects();
        var defeatedVisuals = human.GetArmies().Select(army => armyManager.ArmyDictionary[army.Id]).ToArray();
        Assert.That(defeatedVisuals.Any(visual => visual.GameObject.activeSelf), Is.True,
            "The eliminated army must have a visible object before EndTurn.");
        var survivorVisual = armyManager.ArmyDictionary[survivor.Id];
        var neutralCity = World.Current.GetCities().First(city => city.Clan.ShortName == "Neutral" && city.MusterArmies().Count > 0);
        var neutral = neutralCity.MusterArmies().First();
        var neutralOwner = neutral.Player;
        var neutralCityOwner = neutralCity.Player;
        var tilemap = armyManager.WorldTilemap.GetComponent<UnityEngine.Tilemaps.Tilemap>();
        var neutralCell = tilemap.WorldToCell(armyManager.WorldTilemap.ConvertGameToUnityVector(neutralCity.X, neutralCity.Y));
        var neutralVisual = tilemap.GetTile(neutralCell);
        Assert.That(neutralVisual, Is.Not.Null);
        Assert.That(neutralVisual.name.ToLowerInvariant(), Does.Contain("neutral"));
        var computerTurn = computer.Turn;
        var end = QueueNativeDefeatEndTurn(human);
        var messages = new[] { "Wretched", "As no further human resistance", "The war is over", "visit the sites of your old battles" };
        for (var page = 0; page < messages.Length; page++)
        {
            yield return TickUntilDefeatNotice(messages[page], end, human);
            Assert.That(DefeatNoticeText(), Does.Not.Contain("continue without you"));
            Assert.That(computer.Turn, Is.EqualTo(computerTurn));
            foreach (var visual in defeatedVisuals)
            {
                Assert.That(armyManager.ArmyDictionary.ContainsKey(visual.Army.Id), Is.False);
                Assert.That(visual.GameObject == null || !visual.GameObject.activeSelf, Is.True);
            }
            if (capture) CaptureNativeDefeatNotice("terminal-loss-" + page);
            yield return AdvanceDefeatNotice();
        }
        for (var tick = 0; tick < 4; tick++)
        {
            yield return new WaitForFixedUpdate();
            unity.FixedUpdate();
            AssertNoHumanVictoryPage();
        }
        Assert.That(end.Result, Is.EqualTo(ActionState.Succeeded));
        Assert.That(human.IsHuman && human.IsDead, Is.True);
        Assert.That(computer.Turn, Is.EqualTo(computerTurn), "No extra computer turn before inspection.");
        Assert.That(Game.Current.GameState, Is.EqualTo(GameState.GameOver));
        Assert.That(Game.Current.VictoryOutcome.OutcomeKind, Is.EqualTo(VictoryOutcomeKind.Conquest));
        Assert.That(Game.Current.VictoryOutcome.WinnerClanShortName, Is.EqualTo(computer.Clan.ShortName));
        Assert.That(unity.CampaignResultText, Does.Contain(computer.Clan.DisplayName));
        Assert.That(armyManager.ArmyDictionary[survivor.Id], Is.SameAs(survivorVisual));
        Assert.That(survivorVisual.GameObject != null, Is.True);
        Assert.That(computer.GetArmies().Contains(survivor), Is.True);
        Assert.That(tilemap.GetTile(neutralCell), Is.SameAs(neutralVisual));
        Assert.That(neutral.Player, Is.SameAs(neutralOwner));
        Assert.That(neutralCity.Player, Is.SameAs(neutralCityOwner));
        Assert.That(neutralCity.MusterArmies().Contains(neutral), Is.True);
        AssertConquestInspectionWithoutPeace();
        if (capture) CaptureNativeDefeatNotice("terminal-ai-conquest-inspection");
    }

    [UnityTest, Timeout(90000)]
    public IEnumerator HumanDefeat_HumanConquest_UsesFactualInspectionNotPeaceArt()
    {
        unity.enabled = false;
        unity.InteractiveUI = true;
        var winner = Game.Current.GetCurrentPlayer();
        var loser = Game.Current.Players.Single(player => player != winner);
        loser.IsHuman = false;
        foreach (var city in loser.GetCities().ToArray()) winner.ClaimCity(city);
        var end = QueueNativeDefeatEndTurn(winner);
        yield return TickUntilDefeatNotice("Wretched", end, winner);
        Assert.That(DefeatNoticeText(), Does.Contain(loser.Clan.DisplayName));
        Assert.That(DefeatNoticeText(), Does.Not.Contain("no further human resistance"));
        yield return DrainTimedDefeatNotice();
        unity.FixedUpdate();
        Assert.That(winner.IsHuman && !winner.IsDead, Is.True);
        Assert.That(Game.Current.VictoryOutcome.OutcomeKind, Is.EqualTo(VictoryOutcomeKind.Conquest));
        Assert.That(Game.Current.VictoryOutcome.WinnerClanShortName, Is.EqualTo(winner.Clan.ShortName));
        Assert.That(unity.CampaignResultText, Does.Contain(winner.Clan.DisplayName));
        AssertConquestInspectionWithoutPeace();
        CaptureNativeDefeatNotice("human-conquest-inspection");
    }

    [UnityTest, Timeout(90000)]
    public IEnumerator HumanDefeat_AiCasualtyAtEndTurn_ShowsOnceWithoutHumanExplanation()
    {
        unity.enabled = false;
        unity.InteractiveUI = true;
        var actor = Game.Current.GetCurrentPlayer();
        var victim = Game.Current.Players.Single(player => player != actor);
        actor.IsHuman = false;
        victim.IsHuman = false;
        foreach (var city in victim.GetCities().ToArray()) victim.RazeCity(city);
        var end = new EndTurnCommand(manager.ControllerProvider.GameController, actor);
        manager.ControllerProvider.CommandController.AddCommand(end);
        yield return TickUntilDefeatNotice("Wretched", end, actor);
        Assert.That(victim.IsDead, Is.True);
        Assert.That(DefeatNoticeText(), Does.Contain(victim.Clan.DisplayName));
        Assert.That(DefeatNoticeText(), Does.Not.Contain("no further human resistance"));
        Assert.That(input.InputMode, Is.Not.EqualTo(InputMode.WaitForKey), "AI notices retain timed behavior.");
        yield return DrainTimedDefeatNotice();
        for (var tick = 0; tick < 8; tick++)
        {
            yield return new WaitForFixedUpdate();
            unity.FixedUpdate();
            Assert.That(DefeatNoticeText(), Does.Not.Contain("Wretched"));
            Assert.That(DefeatNoticeText(), Does.Not.Contain("no further human resistance"));
            AssertNoHumanVictoryPage();
        }
        Assert.That(end.Result, Is.EqualTo(ActionState.Succeeded));
        Assert.That(unity.IsExecutionHalted, Is.False);
    }

    [UnityTest, Timeout(90000)]
    public IEnumerator HumanDefeat_ReplacedNotice_RestoresPageWithoutReplayingEndTurn()
    {
        var human = Game.Current.GetCurrentPlayer();
        Game.Current.Players.Single(player => player != human).IsHuman = false;
        PrepareNativeDefeat(human);
        var end = QueueNativeDefeatEndTurn(human);
        yield return TickUntilDefeatNotice("Wretched", end, human);
        var stale = DefeatAcknowledgment();
        var state = TerminalState();
        var committed = unity.LastCommandId;
        var notice = GameObject.FindGameObjectWithTag("NotificationBox").GetComponent<NotificationBox>();
        notice.Notify("Replacement control", double.PositiveInfinity);
        var replacementVersion = notice.Version;
        unity.FixedUpdate();
        Assert.That(unity.IsExecutionHalted, Is.False);
        Assert.That(notice.Version, Is.GreaterThan(replacementVersion));
        Assert.That(DefeatNoticeText(), Does.Contain("Wretched"));
        Assert.That(end.Result, Is.EqualTo(ActionState.Succeeded));
        Assert.That(unity.LastCommandId, Is.EqualTo(committed));
        Assert.That(TerminalState(), Is.EqualTo(state));
        stale.DynamicInvoke();
        unity.FixedUpdate();
        Assert.That(DefeatNoticeText(), Does.Contain("Wretched"), "A callback from the replaced version cannot consume the restored page.");
        yield return AdvanceDefeatNotice();
        yield return TickUntilDefeatNotice("As no further human resistance", end, human);
        Assert.That(TerminalState(), Is.EqualTo(state));
    }

    [UnityTest, Timeout(90000)]
    public IEnumerator HumanDefeat_Reset_CancelsNoticeAndStaleAcknowledgment()
        => VerifyDefeatCancellation(false);

    [UnityTest, Timeout(90000)]
    public IEnumerator HumanDefeat_NormalLoad_CancelsNoticeAndStaleAcknowledgment()
        => VerifyDefeatCancellation(true);

    private IEnumerator VerifyDefeatCancellation(bool load)
    {
        using (var saves = new SaveDirectoryScope(load ? "defeat-load" : "defeat-reset"))
        {
            yield return WaitFor(() => unity.HasCurrentSavePermit());
            PersistanceManager.Save("WISM6.SAV", "Before defeat", unity);
            var path = Path.Combine(saves.Directory, "WISM6.SAV");
            var originalSave = File.ReadAllBytes(path);
            var human = Game.Current.GetCurrentPlayer();
            Game.Current.Players.Single(player => player != human).IsHuman = false;
            PrepareNativeDefeat(human);
            var end = QueueNativeDefeatEndTurn(human);
            yield return TickUntilDefeatNotice("Wretched", end, human);
            var stale = DefeatAcknowledgment();
            var oldGame = Game.Current;
            if (load)
            {
                InvokeRecoveryFixture(() => typeof(GameManager).GetMethod("LoadGame",
                    BindingFlags.Instance | BindingFlags.NonPublic).Invoke(manager, new object[] { path }));
                var command = manager.ControllerProvider.CommandController.GetLastCommand() as LoadGameCommand;
                Assert.That(command, Is.Not.Null);
                var deadline = Time.realtimeSinceStartup + 15f;
                while (command.Result == ActionState.NotStarted && Time.realtimeSinceStartup < deadline)
                {
                    yield return new WaitForFixedUpdate();
                    unity.FixedUpdate();
                }
                Assert.That(command.Result, Is.EqualTo(ActionState.Succeeded));
                Assert.That(unity.LastCommandId, Is.GreaterThanOrEqualTo(command.Id));
                Assert.That(Game.Current, Is.Not.SameAs(oldGame));
                Assert.That(Game.Current.GetCurrentPlayer().IsDead, Is.False);
            }
            else unity.Reset();

            Assert.That(HasPendingDefeatNotice(), Is.False);
            Assert.That(DefeatNoticeText(), Does.Not.Contain("Wretched"));
            Assert.That((input.KeyPressed?.GetInvocationList() ?? Array.Empty<Delegate>()).Contains(stale), Is.False);
            var state = TerminalState();
            var mode = input.InputMode;
            var last = unity.LastCommandId;
            stale.DynamicInvoke();
            Assert.That(TerminalState(), Is.EqualTo(state));
            Assert.That(input.InputMode, Is.EqualTo(mode));
            Assert.That(unity.LastCommandId, Is.EqualTo(last));
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(originalSave));
            Assert.That(unity.IsExecutionHalted, Is.False);
        }
    }

    private Delegate DefeatAcknowledgment()
    {
        var handlers = (input.KeyPressed?.GetInvocationList() ?? Array.Empty<Delegate>())
            .Where(handler => handler.Method.DeclaringType?.FullName?.Contains(nameof(EndTurnProcessor)) == true).ToArray();
        Assert.That(handlers, Has.Length.EqualTo(1));
        return handlers[0];
    }

    private bool HasPendingDefeatNotice()
    {
        var processors = (System.Collections.Generic.List<Wism.Client.CommandProcessors.ICommandProcessor>)typeof(UnityManager)
            .GetField("commandProcessors", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(unity);
        var processor = processors.OfType<EndTurnProcessor>().Single();
        var property = typeof(EndTurnProcessor).GetProperty("HasPendingEliminationPresentation", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(property, Is.Not.Null);
        return (bool)property.GetValue(processor);
    }

    private IEnumerator DrainTimedDefeatNotice()
    {
        var deadline = Time.realtimeSinceStartup + 10f;
        while (HasPendingDefeatNotice() && Time.realtimeSinceStartup < deadline)
        {
            Assert.That(DefeatNoticeText(), Does.Not.Contain("no further human resistance"));
            yield return new WaitForFixedUpdate();
            unity.FixedUpdate();
        }
        Assert.That(HasPendingDefeatNotice(), Is.False);
    }

    private void AssertConquestInspectionWithoutPeace()
    {
        Assert.That(Game.Current.GameState, Is.EqualTo(GameState.GameOver));
        Assert.That(input.InputMode, Is.EqualTo(InputMode.Game));
        Assert.That(unity.CampaignPresentation.IsOpen, Is.False);
        Assert.That(unity.GetComponentsInChildren<RawImage>().Any(image => image.gameObject.activeInHierarchy &&
            image.texture != null && image.texture.name.StartsWith("Peace", StringComparison.Ordinal)), Is.False);
        Assert.That(DefeatNoticeText(), Does.Not.Contain("An offer of peace"));
        var state = TerminalState();
        var queued = manager.ControllerProvider.CommandController.GetLastCommand().Id;
        Assert.That(input.TryExecuteGameplayAction(GameplayAction.EndTurn), Is.False);
        Assert.That(input.TryExecuteGameplayAction(GameplayAction.NextArmy), Is.False);
        Assert.That(manager.ControllerProvider.CommandController.GetLastCommand().Id, Is.EqualTo(queued));
        Assert.That(TerminalState(), Is.EqualTo(state));
    }

    private void CaptureNativeDefeatNotice(string name)
    {
        var text = GameObject.FindGameObjectWithTag("NotificationBox").GetComponent<Text>();
        Assert.That(text.text, Is.Not.Empty);
        var canvas = text.GetComponentInParent<Canvas>();
        Assert.That(canvas, Is.Not.Null);
        var mode = canvas.renderMode;
        var camera = canvas.worldCamera;
        var distance = canvas.planeDistance;
        var state = TerminalState();
        try
        {
            Canvas.ForceUpdateCanvases();
            CaptureUiCanvas(canvas, name, Screen.width, Screen.height);
            TestContext.WriteLine("Rendered native notice: " + text.text);
        }
        finally
        {
            canvas.renderMode = mode;
            canvas.worldCamera = camera;
            canvas.planeDistance = distance;
        }
        Assert.That(TerminalState(), Is.EqualTo(state));
    }
}
