using System.Collections;
using System.Linq;
using Assets.Scripts.Managers;
using Assets.Scripts.UI;
using Assets.Tests.PlayMode;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Wism.Client.Core;

public sealed partial class ArmyUiInputTests
{
    [UnityTest]
    public IEnumerator CampaignPresentation_TreatyAfterHandoffInspectsWinnerAndSavesWithoutRotating()
    {
        using (var saves = new SaveDirectoryScope("treaty-inspection"))
        {
            yield return SavePermitTestWait.Until(unity, "Before handoff");
            var winner = Game.Current.GetCurrentPlayer();
            Assert.That(PersistanceManager.SaveHumanTurnStart(unity), Is.True);
            var checkpoint = AutosavePath(saves.Directory);
            var original = System.IO.File.ReadAllBytes(checkpoint);
            SetPresentationOffer();
            var offer = Game.Current.VictoryOutcome;
            Game.Current.EndTurn();
            var scheduled = Game.Current.GetCurrentPlayer();
            Assert.That(scheduled, Is.Not.SameAs(winner));
            scheduled.IsHuman = false;
            Game.Current.SetVictoryOutcome(offer);
            yield return OpenSurrenderChoice();
            yield return PressJourneyButton(CampaignButton("AcceptSurrender"));
            yield return WaitFor(() => unity.CampaignPresentation.Page == CampaignPage.Victory);
            Assert.Throws<System.InvalidOperationException>(() => PersistanceManager.Save("WISM4.SAV", "Too soon", unity));
            for (var i = 0; i < 3; ++i)
                yield return PressJourneyButton(CampaignButton("CampaignContinue"));
            yield return new WaitForFixedUpdate();
            yield return null;
            Assert.That(Game.Current.GetCurrentPlayer(), Is.SameAs(scheduled));
            Assert.That(Game.Current.GameState, Is.EqualTo(GameState.GameOver));
            Assert.That(winner.Capitol.Player, Is.SameAs(winner));
            Assert.That(unity.CanNavigateToCapital, Is.True);
            winner.IsHuman = false;
            Assert.Throws<System.InvalidOperationException>(() => PersistanceManager.Save("WISM4.SAV", "AI", unity));
            winner.IsHuman = true;
            var frozen = TerminalState();
            yield return PressJourneyKey(Key.C);
            PersistanceManager.Save("WISM4.SAV", "Peace", unity);
            Assert.Throws<System.InvalidOperationException>(() => PersistanceManager.SaveHumanTurnStart(unity));
            Assert.That(System.IO.File.ReadAllBytes(checkpoint), Is.EqualTo(original));
            Assert.That(TerminalState(), Is.EqualTo(frozen));
            var saved = PersistanceManager.LoadEntities(System.IO.Path.Combine(saves.Directory, "WISM4.SAV"), unity);
            Assert.That(saved.WismGameEntity.VictoryOutcome.WinnerClanShortName, Is.EqualTo(winner.Clan.ShortName));
            Assert.That(saved.WismGameEntity.GameState, Is.EqualTo(GameState.GameOver));
        }
    }

    [UnityTest]
    public IEnumerator CampaignArtwork_AcceptSequenceRendersOriginalArtAndLiveMessages()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        SetPresentationOffer();
        var winner = Game.Current.GetCurrentPlayer();
        yield return WaitFor(() => unity.CampaignPresentation.Page == CampaignPage.Arrival);
        CaptureCampaignPage(CampaignPage.Arrival);
        yield return PressJourneyButton(CampaignButton("CampaignContinue"));
        CaptureCampaignPage(CampaignPage.Scroll);
        yield return PressJourneyButton(CampaignButton("CampaignContinue"));
        CaptureCampaignPage(CampaignPage.Surrender);
        yield return PressJourneyButton(CampaignButton("AcceptSurrender"));
        yield return WaitFor(() => unity.CampaignPresentation.Page == CampaignPage.Victory);
        Assert.That(CampaignMessage(), Does.Contain(winner.Clan.DisplayName));
        CaptureCampaignPage(CampaignPage.Victory);
        yield return PressJourneyButton(CampaignButton("CampaignContinue"));
        Assert.That(CampaignMessage(), Does.Contain(World.Current.Name));
        CaptureCampaignPage(CampaignPage.Dominion);
        yield return PressJourneyButton(CampaignButton("CampaignContinue"));
        CaptureCampaignPage(CampaignPage.Inspection);
        yield return PressJourneyButton(CampaignButton("CampaignContinue"));
        Assert.That(unity.CampaignPresentation.IsOpen, Is.False);
        Assert.That(Game.Current.GameState, Is.EqualTo(GameState.GameOver));
    }

    [UnityTest]
    public IEnumerator CampaignArtwork_RejectRendersOriginalArtAndKeepsWarActive()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        SetPresentationOffer();
        yield return OpenSurrenderChoice();
        yield return PressJourneyButton(CampaignButton("RejectSurrender"));
        Assert.That(Game.Current.VictoryOutcome.OutcomeKind, Is.EqualTo(VictoryOutcomeKind.RejectedSurrender));
        var state = TerminalState();
        CaptureCampaignPage(CampaignPage.Rejection);
        Assert.That(Game.Current.GameState, Is.Not.EqualTo(GameState.GameOver));
        yield return PressJourneyButton(CampaignButton("CampaignContinue"));
        Assert.That(TerminalState(), Is.EqualTo(state));
    }

    private string CampaignMessage() => unity.GetComponentsInChildren<Text>()
        .Single(text => text.name == "Message" && text.transform.parent.name == "CampaignPanel").text;

    private void CaptureCampaignPage(CampaignPage expected)
    {
        Assert.That(unity.CampaignPresentation.Page, Is.EqualTo(expected));
        var canvas = unity.GetComponentsInChildren<Canvas>().Single(item => item.name == "CampaignCanvas");
        Canvas.ForceUpdateCanvases();
        var images = canvas.GetComponentsInChildren<RawImage>();
        Assert.That(images.Length, Is.EqualTo(expected == CampaignPage.Arrival || expected == CampaignPage.Scroll || expected == CampaignPage.Rejection ? 2 : 1));
        foreach (var image in images)
        {
            Assert.That(image.enabled, Is.True);
            Assert.That(image.texture, Is.Not.Null);
            Assert.That(image.uvRect.xMin, Is.GreaterThan(0));
            Assert.That(image.uvRect.yMin, Is.GreaterThan(0));
            Assert.That(image.uvRect.xMax, Is.LessThan(1));
            Assert.That(image.uvRect.yMax, Is.LessThan(1));
            Assert.That(image.raycastTarget, Is.False);
        }
        foreach (var button in canvas.GetComponentsInChildren<Button>())
        {
            var corners = new Vector3[4];
            ((RectTransform)button.transform).GetWorldCorners(corners);
            Assert.That(corners.All(p => p.x >= 0 && p.y >= 0 && p.x <= Screen.width && p.y <= Screen.height), Is.True);
            Assert.That(button.interactable, Is.True);
        }
        // Real UI rendering in the Editor; this is not an on-screen packaged-player capture.
        CaptureUiCanvas(canvas, "campaign-art-" + expected, Screen.width, Screen.height);
    }

    // Exercise presentation with a durable eligible offer; the core suite owns its city thresholds.
    private void SetPresentationOffer()
    {
        var player = Game.Current.GetCurrentPlayer();
        var standings = new[] { new VictoryClanStanding(player.Clan.ShortName, player.Clan.DisplayName, 50, 20, 500, true, false) }
            .Concat(Enumerable.Range(0, 7).Select(i => new VictoryClanStanding("rival" + i, "Rival " + i, 4, 3, 40, false, false))).ToArray();
        var offer = VictoryEvaluator.EvaluateClassicSurrender(standings, 80, player.Turn);
        Assert.That(offer.SurrenderEligible, Is.True);
        Game.Current.SetVictoryOutcome(offer);
        unity.InteractiveUI = true;
    }

    private Button CampaignButton(string name) => unity.GetComponentsInChildren<Button>(true).Single(button => button.name == name);

    private IEnumerator OpenSurrenderChoice()
    {
        yield return WaitFor(() => unity.CampaignPresentation.Page == CampaignPage.Arrival);
        yield return PressJourneyButton(CampaignButton("CampaignContinue"));
        Assert.That(unity.CampaignPresentation.Page, Is.EqualTo(CampaignPage.Scroll));
        yield return PressJourneyButton(CampaignButton("CampaignContinue"));
        Assert.That(unity.CampaignPresentation.Page, Is.EqualTo(CampaignPage.Surrender));
    }

    [UnityTest]
    public IEnumerator CampaignPresentation_AcceptTransfersRealmThenFreezesForInspection()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        SetPresentationOffer();
        var winner = Game.Current.GetCurrentPlayer();
        var before = TerminalState();
        yield return OpenSurrenderChoice();
        for (int i = 0; i < 20; i++) yield return new WaitForFixedUpdate();
        Assert.That(TerminalState(), Is.EqualTo(before), "An unanswered offer must pause without granting victory.");
        yield return PressJourneyKey(Key.E);
        Assert.That(TerminalState(), Is.EqualTo(before));
        yield return PressJourneyButton(CampaignButton("AcceptSurrender"));
        yield return WaitFor(() => unity.CampaignPresentation.Page == CampaignPage.Victory);
        Assert.That(Game.Current.GameState, Is.EqualTo(GameState.GameOver));
        Assert.That(Game.Current.VictoryOutcome.OutcomeKind, Is.EqualTo(VictoryOutcomeKind.InspectionMode));
        Assert.That(World.Current.GetCities().All(city => city.Player == winner || city.Clan.ShortName == "Neutral"), Is.True);
        Assert.That(Game.Current.Players.Where(player => player != winner).All(player => player.GetArmies().Count == 0), Is.True);
        var terminal = TerminalState();
        unity.CampaignPresentation.Decide(true);
        unity.CampaignPresentation.Decide(false);
        yield return PressJourneyButton(CampaignButton("CampaignContinue"));
        Assert.That(unity.CampaignPresentation.Page, Is.EqualTo(CampaignPage.Dominion));
        yield return PressJourneyButton(CampaignButton("CampaignContinue"));
        Assert.That(unity.CampaignPresentation.Page, Is.EqualTo(CampaignPage.Inspection));
        yield return PressJourneyButton(CampaignButton("CampaignContinue"));
        Assert.That(unity.CampaignPresentation.IsOpen, Is.False);
        for (int i = 0; i < 20; i++) yield return new WaitForFixedUpdate();
        Assert.That(TerminalState(), Is.EqualTo(terminal));
        Assert.That(input.InputMode, Is.EqualTo(InputMode.Game));
        Assert.That(unity.CampaignResultText, Does.Contain(winner.Clan.DisplayName));
        unity.GameMenu.Open();
        Assert.That(MenuButton("LoadGame").interactable, Is.True);
    }

    [UnityTest]
    public IEnumerator CampaignPresentation_RejectKeepsOwnershipAndDoesNotReoffer()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        SetPresentationOffer();
        var ownership = World.Current.GetCities().Select(city => city.Player).ToArray();
        int turn = Game.Current.GetCurrentPlayer().Turn;
        yield return OpenSurrenderChoice();
        yield return PressJourneyButton(CampaignButton("RejectSurrender"));
        Assert.That(unity.CampaignPresentation.Page, Is.EqualTo(CampaignPage.Rejection));
        Assert.That(Game.Current.VictoryOutcome.OutcomeKind, Is.EqualTo(VictoryOutcomeKind.RejectedSurrender));
        Assert.That(Game.Current.GameState, Is.Not.EqualTo(GameState.GameOver));
        yield return PressJourneyButton(CampaignButton("CampaignContinue"));
        for (int i = 0; i < 20; i++) yield return new WaitForFixedUpdate();
        Assert.That(unity.CampaignPresentation.IsOpen, Is.False);
        Assert.That(World.Current.GetCities().Select(city => city.Player).ToArray(), Is.EqualTo(ownership));
        Assert.That(Game.Current.GetCurrentPlayer().Turn, Is.EqualTo(turn));
        Assert.That(input.CanAcceptGameplayInput, Is.True);
        unity.InteractiveUI = false;
        yield return PressJourneyKey(Key.E);
        yield return new WaitForLastCommand(manager.ControllerProvider);
        Assert.That(Game.Current.VictoryOutcome.OutcomeKind, Is.EqualTo(VictoryOutcomeKind.RejectedSurrender));
        Assert.That(unity.CampaignPresentation.IsOpen, Is.False);
    }

    [UnityTest]
    public IEnumerator CampaignPresentation_LoadedOfferResumesWithoutQueuedEndTurn()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        SetPresentationOffer();
        var snapshot = Game.Current.Snapshot();
        var load = new Wism.Client.Commands.Games.LoadGameCommand(manager.ControllerProvider.GameController, snapshot);
        Assert.That(load.Execute(), Is.EqualTo(Wism.Client.Controllers.ActionState.Succeeded));
        unity.Reset();
        unity.InteractiveUI = true;
        yield return OpenSurrenderChoice();
        yield return PressJourneyButton(CampaignButton("RejectSurrender"));
        Assert.That(Game.Current.VictoryOutcome.OutcomeKind, Is.EqualTo(VictoryOutcomeKind.RejectedSurrender));
        yield return PressJourneyButton(CampaignButton("CampaignContinue"));
        Assert.That(input.InputMode, Is.EqualTo(InputMode.Game));
    }

    [UnityTest]
    public IEnumerator CampaignPresentation_AllAiUsesOnlyPersistentResult()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        foreach (var player in Game.Current.Players) player.IsHuman = false;
        unity.InteractiveUI = true;
        Game.Current.Transition(GameState.GameOver);
        var before = TerminalState();
        for (int i = 0; i < 20; i++) yield return new WaitForFixedUpdate();
        Assert.That(unity.CampaignPresentation.IsOpen, Is.False);
        Assert.That(unity.CampaignResultText, Is.Not.Empty);
        Assert.That(TerminalState(), Is.EqualTo(before));
        Assert.That(input.InputMode, Is.EqualTo(InputMode.Game));
    }

    [UnityTest]
    public IEnumerator CampaignPresentation_UnknownWinnerDoesNotInventAVictor()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        unity.InteractiveUI = true;
        Game.Current.Transition(GameState.GameOver);
        yield return new WaitForFixedUpdate();
        Assert.That(unity.CampaignPresentation.IsOpen, Is.False);
        Assert.That(unity.CampaignResultText, Is.EqualTo("The war is over. You may inspect the realm."));
    }

    [UnityTest]
    public IEnumerator CampaignPresentation_EliminatedHumanIsNotAnAiOnlyCampaign()
    {
        // A dead human remains a human participant, but AI conquest is not a human
        // victory presentation. Preserve the winner fact without an extra AI turn.
        yield return RunTerminalHumanLoss(false);
    }

    [UnityTest] public IEnumerator CampaignPresentation_Viewport1024() => CampaignViewport(1024, 768);
    [UnityTest] public IEnumerator CampaignPresentation_Viewport1280() => CampaignViewport(1280, 720);
    [UnityTest] public IEnumerator CampaignPresentation_Viewport1920() => CampaignViewport(1920, 1080);
    [UnityTest] public IEnumerator CampaignPresentation_ViewportUltrawide() => CampaignViewport(2560, 1080);

    private IEnumerator CampaignViewport(int width, int height)
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        AssertBatchWindowless();
        int oldWidth = Screen.width, oldHeight = Screen.height;
        try
        {
            ApplyViewport(width, height);
            yield return null;
            yield return null;
            Assert.That(Screen.width, Is.EqualTo(width));
            Assert.That(Screen.height, Is.EqualTo(height));
            SetPresentationOffer();
            yield return OpenSurrenderChoice();
            Canvas.ForceUpdateCanvases();
            foreach (var name in new[] { "AcceptSurrender", "RejectSurrender" })
            {
                var rect = (RectTransform)CampaignButton(name).transform;
                var corners = new Vector3[4];
                rect.GetWorldCorners(corners);
                Assert.That(corners.All(point => point.x >= 0 && point.y >= 0 && point.x <= Screen.width && point.y <= Screen.height), Is.True);
                Assert.That(CampaignButton(name).GetComponentInChildren<Text>().preferredWidth, Is.LessThan(rect.rect.width));
            }
            var canvas = unity.GetComponentsInChildren<Canvas>().Single(item => item.name == "CampaignCanvas");
            CaptureUiCanvas(canvas, "campaign-surrender", width, height);
            yield return null;
            Canvas.ForceUpdateCanvases();
            var buttonRect = (RectTransform)CampaignButton("RejectSurrender").transform;
            yield return Tap(RectTransformUtility.WorldToScreenPoint(null, buttonRect.TransformPoint(buttonRect.rect.center)));
            Assert.That(unity.CampaignPresentation.Page, Is.EqualTo(CampaignPage.Rejection));
        }
        finally { ApplyViewport(oldWidth, oldHeight); }
    }
}
