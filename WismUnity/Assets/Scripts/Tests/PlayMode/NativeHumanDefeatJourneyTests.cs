using System;
using System.Collections;
using System.Linq;
using Assets.Scripts.Managers;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Wism.Client.Commands.Players;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.Modules;

public sealed partial class ArmyUiInputTests
{
    [UnityTest, Timeout(90000)]
    public IEnumerator HumanDefeat_RazedLastCity_EndTurnAnnouncesBeforeComputerWork()
    {
        var human = Game.Current.GetCurrentPlayer();
        var computer = Game.Current.Players.Single(player => player != human);
        computer.IsHuman = false;
        PrepareNativeDefeat(human);
        var turn = computer.Turn;
        var end = QueueNativeDefeatEndTurn(human);

        yield return TickUntilDefeatNotice("Wretched", end, human);
        Assert.That(DefeatNoticeText(), Does.Contain(human.Clan.DisplayName));
        Assert.That(human.IsDead, Is.True);
        Assert.That(human.GetArmies(), Is.Empty);
        Assert.That(computer.Turn, Is.EqualTo(turn));
        AssertNoHumanVictoryPage();
        // The one-computer terminal/inspection policy is deliberately not asserted here.
    }

    [UnityTest, Timeout(90000)]
    public IEnumerator HumanDefeat_LastHuman_TwoComputersExplainThenContinueWar()
    {
        var human = Game.Current.GetCurrentPlayer();
        var computer = Game.Current.Players.Single(player => player != human);
        computer.IsHuman = false;
        var second = Player.Create(Clan.Create(ModFactory.FindClanInfo("OrcsOfKor")));
        second.IsHuman = false;
        Assert.That(Game.Current.Players.Any(player => player.Clan.ShortName == second.Clan.ShortName), Is.False);
        var map = World.Current.Map;
        Assert.That(map.GetLength(0), Is.EqualTo(40));
        Assert.That(map.GetLength(1), Is.EqualTo(18));
        for (var x = 20; x <= 21; x++)
        for (var y = 14; y <= 15; y++)
        {
            Assert.That(map[x, y].City, Is.Null);
            Assert.That(map[x, y].Location, Is.Null);
            Assert.That(map[x, y].GetAllArmies(), Is.Empty);
        }
        second.Capitol = AddNativeGarrisonCity("DefeatContinuationHome", 20, 14, second);
        Game.Current.Players.Add(second);
        Assert.That(Game.Current.Players.Count(player => !player.IsHuman && player.GetCities().Count > 0), Is.EqualTo(2));
        PrepareNativeDefeat(human);
        var provider = manager.ControllerProvider;
        var end = QueueNativeDefeatEndTurn(human);

        yield return TickUntilDefeatNotice("Wretched", end, human);
        yield return AdvanceDefeatNotice();
        yield return TickUntilDefeatNotice("As no further human resistance", end, human);
        CaptureNativeDefeatNotice("ongoing-loss-no-human-resistance");
        yield return AdvanceDefeatNotice();
        yield return TickUntilDefeatNotice("will continue without you", end, human);
        CaptureNativeDefeatNotice("ongoing-loss-continue-without-human");
        yield return AdvanceDefeatNotice();
        yield return TickUntilDefeatNotice("visit the sites of your old battles", end, human);
        CaptureNativeDefeatNotice("ongoing-loss-old-battles");
        Assert.That(Game.Current.GameState, Is.Not.EqualTo(GameState.GameOver));
        Assert.That(Game.Current.VictoryOutcome == null ||
            Game.Current.VictoryOutcome.OutcomeKind == VictoryOutcomeKind.None, Is.True);
        yield return AdvanceDefeatNotice();

        var deadline = Time.realtimeSinceStartup + 30f;
        while (!HasCompletedComputerStart(end.Id) && Time.realtimeSinceStartup < deadline)
        {
            yield return new WaitForFixedUpdate();
            unity.FixedUpdate();
            AssertNoHumanVictoryPage();
        }
        Assert.That(HasCompletedComputerStart(end.Id), Is.True,
            "After the final acknowledgment, actual native computer startup must execute.");
        Assert.That(end.Result, Is.EqualTo(ActionState.Succeeded));
        Assert.That(human.IsHuman && human.IsDead, Is.True, "Do not rewrite the defeated human as an AI player.");
        Assert.That(Game.Current.GameState, Is.Not.EqualTo(GameState.GameOver));
        Assert.That(manager.ControllerProvider, Is.SameAs(provider));
        Assert.That(unity.ExecutionMode, Is.EqualTo(ExecutionMode.Running));
    }

    [UnityTest, Timeout(90000)]
    public IEnumerator HumanDefeat_HotseatSurvivor_AnnouncesWithoutNoHumanExplanation()
    {
        var human = Game.Current.GetCurrentPlayer();
        var survivor = Game.Current.Players.Single(player => player != human);
        Assert.That(survivor.IsHuman, Is.True);
        PrepareNativeDefeat(human);
        var end = QueueNativeDefeatEndTurn(human);
        yield return TickUntilDefeatNotice("Wretched", end, human);
        Assert.That(DefeatNoticeText(), Does.Not.Contain("no further human resistance"));
        Assert.That(DefeatNoticeText(), Does.Not.Contain("without you"));
        Assert.That(human.IsDead, Is.True);
        Assert.That(survivor.IsDead, Is.False);
        Assert.That(survivor.GetCities().Count, Is.GreaterThan(0));
        // Only the ordering boundary is tested; this does not prescribe a new terminal rule.
    }

    [UnityTest, Timeout(90000)]
    public IEnumerator HumanDefeat_IgnoreGameOver_CitylessHumanDoesNotEnterDefeatFlow()
    {
        var human = Game.Current.GetCurrentPlayer();
        var next = Game.Current.Players.Single(player => player != human);
        Assert.That(next.IsHuman, Is.True);
        Game.Current.IgnoreGameOver = true;
        PrepareNativeDefeat(human);
        var end = QueueNativeDefeatEndTurn(human);
        for (var tick = 0; tick < 12; tick++)
        {
            yield return new WaitForFixedUpdate();
            unity.FixedUpdate();
            Assert.That(DefeatNoticeText(), Does.Not.Contain("Wretched"));
            Assert.That(DefeatNoticeText(), Does.Not.Contain("no further human resistance"));
        }
        Assert.That(end.Result, Is.EqualTo(ActionState.Succeeded));
        Assert.That(human.IsDead, Is.False);
        Assert.That(hero.IsDead, Is.False);
        Assert.That(Game.Current.GetCurrentPlayer(), Is.SameAs(next));
    }

    private void PrepareNativeDefeat(Player human)
    {
        var commands = manager.ControllerProvider.CommandController;
        Assert.That(commands.CommandExists(unity.LastCommandId + 1), Is.False);
        Assert.That(Game.Current.GameState, Is.EqualTo(GameState.Ready));
        Assert.That(human.Clan.ShortName, Is.EqualTo("Sirians"));
        Assert.That(human.IsHuman && !human.IsDead, Is.True);
        Assert.That(human.GetCities(), Has.Count.EqualTo(1));
        Assert.That(hero.IsDead, Is.False);
        unity.enabled = false;
        // Construct the reported post-raze position. Raze input/cutscene coverage is separate.
        human.RazeCity(human.GetCities().Single());
        Assert.That(human.GetCities(), Is.Empty);
        Assert.That(human.IsDead, Is.False);
        unity.InteractiveUI = true;
    }

    private EndTurnCommand QueueNativeDefeatEndTurn(Player human)
    {
        Assert.That(input.CanAcceptGameplayInput, Is.True);
        manager.EndTurn();
        var command = manager.ControllerProvider.CommandController.GetLastCommand() as EndTurnCommand;
        Assert.That(command, Is.Not.Null);
        Assert.That(command.Player, Is.SameAs(human));
        Assert.That(command.Result, Is.EqualTo(ActionState.NotStarted));
        return command;
    }

    private IEnumerator TickUntilDefeatNotice(string text, EndTurnCommand end, Player human)
    {
        var deadline = Time.realtimeSinceStartup + 10f;
        while (!DefeatNoticeText().Contains(text) && Time.realtimeSinceStartup < deadline)
        {
            yield return new WaitForFixedUpdate();
            // Drive the real native task loop one boundary at a time. Do not depend on how
            // many FixedUpdates happen between ordinary coroutine frame observations.
            unity.FixedUpdate();
            AssertNoNextSeatWork(end.Id, human);
            AssertNoHumanVictoryPage();
        }
        Assert.That(DefeatNoticeText(), Does.Contain(text), "Expected ordered defeat message before any next-seat work.");
        AssertNoNextSeatWork(end.Id, human);
        // The reference establishes ordering, not whether every page is timed or
        // key-acknowledged. If the native surface requests acknowledgment, prove its gate.
        for (var tick = 0; input.InputMode == InputMode.WaitForKey && tick < 3; tick++)
        {
            yield return new WaitForFixedUpdate();
            unity.FixedUpdate();
            Assert.That(DefeatNoticeText(), Does.Contain(text));
            AssertNoNextSeatWork(end.Id, human);
        }
    }

    private IEnumerator AdvanceDefeatNotice()
    {
        if (input.InputMode != InputMode.WaitForKey)
        {
            yield return null;
            yield break;
        }
        InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.Space));
        yield return null;
        InputSystem.QueueStateEvent(keyboard, new KeyboardState());
        yield return null;
    }

    private string DefeatNoticeText()
    {
        var notice = GameObject.FindGameObjectWithTag("NotificationBox").GetComponent<Text>();
        return notice.text + "\n" + string.Join("\n", unity.GetComponentsInChildren<Text>()
            .Where(text => text.gameObject.activeInHierarchy).Select(text => text.text));
    }

    private void AssertNoNextSeatWork(int after, Player defeated)
    {
        var commands = manager.ControllerProvider.CommandController;
        for (var id = after + 1; id <= commands.GetLastCommand().Id; id++)
        {
            if (!commands.CommandExists(id)) continue;
            var command = commands.GetCommand(id);
            if (command.Player != null && command.Player != defeated)
                Assert.That(command.Result, Is.EqualTo(ActionState.NotStarted),
                    "Next-seat command executed before defeat acknowledgment: " + id + ":" + command.GetType().Name);
        }
    }

    private bool HasCompletedComputerStart(int after)
    {
        var commands = manager.ControllerProvider.CommandController;
        for (var id = after + 1; id <= unity.LastCommandId; id++)
            if (commands.CommandExists(id) && commands.GetCommand(id) is StartTurnCommand start &&
                !start.Player.IsHuman && start.Result == ActionState.Succeeded) return true;
        return false;
    }

    private void AssertNoHumanVictoryPage()
    {
        Assert.That(unity.CampaignPresentation.Page, Is.Not.EqualTo(Assets.Scripts.UI.CampaignPage.Victory));
        Assert.That(unity.CampaignPresentation.Page, Is.Not.EqualTo(Assets.Scripts.UI.CampaignPage.Dominion));
        Assert.That(DefeatNoticeText(), Does.Not.Contain("You have won"));
    }
}
