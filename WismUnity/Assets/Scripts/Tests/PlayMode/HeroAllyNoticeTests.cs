using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Assets.Scripts.Managers;
using Assets.Scripts.UI;
using Assets.Tests.PlayMode;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Wism.Client.Commands.Players;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;

// New-hero presentation: the recruited hero's ally notice holds the native queue (production
// review/renewal come next) until it times out or is acknowledged, without changing the hire,
// the conscription command or queue order; the offered city is outlined on the HUD minimap
// while the offer/announcement owns it. Offer generation is fixed (FixedHeroOffer); real
// processors, UI, hiring and ally delivery run.
public sealed partial class ArmyUiInputTests
{
    [UnityTest]
    public IEnumerator HeroAllyNotice_HoldsQueueUntilAcknowledged()
    {
        var setup = new AllyHire();
        yield return QueueAllyHire(setup, 2, 100);
        var player = setup.Player;
        var city = player.Capitol;
        var overlay = MainMinimapOverlay();
        Assert.That(HeroCityMarker.MarkedCity, Is.SameAs(city), "The offered city is outlined while the offer is shown.");
        Assert.That(HeroCityMarker.Owner, Is.SameAs(setup.Recruit), "The marker is bound to this offer.");
        Assert.That(overlay.RouteDirections, Is.Not.Null);
        Assert.That(overlay.RouteDirections(city), Is.EqualTo(HeroCityMarker.OutlineBits));
        yield return AcceptAndName(setup, "Ada");

        int conscriptId = setup.Hire.Id + 1;
        Assert.That(NoticeText(), Is.EqualTo("2 Light Infantry units offer to join Ada"));
        Assert.That(setup.Commands.CommandExists(conscriptId) &&
            setup.Commands.GetCommand(conscriptId) is ConscriptArmiesCommand, Is.True,
            "Conscription is appended directly after the hire, as before.");
        Assert.That(setup.Commands.GetLastCommand().Id, Is.EqualTo(conscriptId), "Exactly one command appended.");

        // Symptom: without the hold, the hire completes here and later commands replace the notice.
        for (int frame = 0; frame < 5; frame++) yield return null;
        Assert.That(unity.LastCommandId, Is.LessThan(setup.Hire.Id), "The queue waits on the ally notice.");
        Assert.That(NoticeText(), Is.EqualTo("2 Light Infantry units offer to join Ada"), "The notice is not replaced.");
        Assert.That(input.InputMode, Is.EqualTo(InputMode.WaitForKey));
        Assert.That(HeroCityMarker.MarkedCity, Is.SameAs(city), "The marker stays while the notice owns it.");
        Assert.That(player.Gold, Is.EqualTo(900), "Exactly one gold debit.");
        Assert.That(player.GetArmies().Except(setup.Before).OfType<Hero>().Count(), Is.EqualTo(1), "Exactly one hero.");
        Assert.That(setup.Commands.GetLastCommand().Id, Is.EqualTo(conscriptId), "Repeated processor polls append nothing.");

        // Deliberate acknowledgment (InputManager's WaitForKey dispatch) in a later frame.
        input.KeyPressed?.Invoke();
        yield return WaitFor(() => unity.LastCommandId >= conscriptId && input.InputMode == InputMode.Game);
        Assert.That(NoticeText(), Is.Empty, "The acknowledged notice is dismissed.");
        Assert.That(HeroCityMarker.MarkedCity, Is.Null, "The marker is cleared at the end.");
        Assert.That(overlay.RouteDirections, Is.Null);
        Assert.That(setup.Commands.GetLastCommand().Id, Is.EqualTo(conscriptId));
        Assert.That(player.Gold, Is.EqualTo(900));
        Assert.That(player.GetArmies().Count, Is.EqualTo(setup.Before.Length + 3), "One hero and two allies.");
    }

    [UnityTest]
    public IEnumerator HeroAllyNotice_RunsItsCourseWithoutAcknowledgment()
    {
        var setup = new AllyHire();
        yield return QueueAllyHire(setup, 1, 0);
        yield return AcceptAndName(setup, "Ada");
        float shown = Time.realtimeSinceStartup;
        Assert.That(NoticeText(), Is.EqualTo("A Light Infantry unit offers to join Ada"));
        yield return WaitFor(() => unity.LastCommandId >= setup.Hire.Id + 1 && input.InputMode == InputMode.Game);
        Assert.That(Time.realtimeSinceStartup - shown, Is.GreaterThanOrEqualTo(NotificationBox.DefaultInterval - 0.25f),
            "The notice is held for its normal duration.");
        Assert.That(HeroCityMarker.MarkedCity, Is.Null);
        Assert.That(setup.Player.GetArmies().Count, Is.EqualTo(setup.Before.Length + 2));
    }

    [UnityTest]
    public IEnumerator HeroAllyNotice_ForeignReplacementReleasesWithoutErasingIt()
    {
        var setup = new AllyHire();
        yield return QueueAllyHire(setup, 1, 0);
        yield return AcceptAndName(setup, "Ada");
        for (int frame = 0; frame < 2; frame++) yield return null;
        Assert.That(unity.LastCommandId, Is.LessThan(setup.Hire.Id));
        unity.NotifyUser("A later notice");
        yield return WaitFor(() => unity.LastCommandId >= setup.Hire.Id);
        Assert.That(NoticeText(), Is.EqualTo("A later notice"), "The hold never clears a notice it does not own.");
        Assert.That(setup.Hire.Result, Is.EqualTo(Wism.Client.Controllers.ActionState.Succeeded),
            "Presentation never relabels the completed hire.");
        Assert.That(setup.Player.GetArmies().OfType<Hero>().Count(hero => hero.DisplayName == "Ada"), Is.EqualTo(1));
    }

    [UnityTest]
    public IEnumerator HeroAllyNotice_ZeroAlliesDoesNotHold()
    {
        var setup = new AllyHire();
        yield return QueueAllyHire(setup, 0, 0);
        yield return AcceptAndName(setup, "Ada");
        float named = Time.realtimeSinceStartup;
        yield return WaitFor(() => unity.LastCommandId >= setup.Hire.Id && input.InputMode == InputMode.Game);
        Assert.That(Time.realtimeSinceStartup - named, Is.LessThan(NotificationBox.DefaultInterval - 0.5f));
        Assert.That(setup.Commands.GetLastCommand().Id, Is.EqualTo(setup.Hire.Id), "No conscription without allies.");
        Assert.That(HeroCityMarker.MarkedCity, Is.Null, "The marker ends with the hire.");
    }

    [UnityTest]
    public IEnumerator HeroAllyNotice_NoUiAndAiNeverHold()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        var player = Game.Current.GetCurrentPlayer();
        bool wasHuman = player.IsHuman;
        bool wasInteractive = unity.InteractiveUI;
        bool driverWasEnabled = unity.enabled;
        var doTasks = typeof(UnityManager).GetMethod("DoTasks",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.That(doTasks, Is.Not.Null, "Fixture: UnityManager.DoTasks drives one queued command.");
        // Automatic updates are off: only the known queue below is driven, so no unrelated AI
        // decision can run between the hire and the assertions.
        unity.enabled = false;
        try
        {
            foreach (var interactive in new[] { false, true })
            {
                unity.InteractiveUI = interactive;
                player.IsHuman = !interactive; // a no-UI human first, then an interactive AI
                var commands = manager.ControllerProvider.CommandController;
                var recruit = new FixedHeroOffer(manager.ControllerProvider.PlayerController, player)
                {
                    HeroTile = player.Capitol.Tile, HeroPrice = 0, HeroDisplayName = "Auto Hero " + interactive,
                    HeroAllies = new List<ArmyInfo> { ModFactory.FindArmyInfo("LightInfantry") }
                };
                var hire = new HireHeroCommand(manager.ControllerProvider.PlayerController, recruit);
                commands.AddCommand(recruit);
                commands.AddCommand(hire);
                Assert.That(unity.LastCommandId, Is.EqualTo(recruit.Id - 1), "Fixture: the queue is drained to the offer.");
                for (int step = 0; step < 6 && unity.LastCommandId < hire.Id + 1; step++)
                {
                    doTasks.Invoke(unity, null);
                    yield return null;
                }
                Assert.That(unity.LastCommandId, Is.EqualTo(hire.Id + 1), "Offer, hire and conscription ran without a hold.");
                Assert.That(commands.GetCommand(hire.Id + 1), Is.InstanceOf<ConscriptArmiesCommand>(), "Order unchanged.");
                Assert.That(commands.GetLastCommand().Id, Is.EqualTo(hire.Id + 1), "Nothing else was queued.");
                Assert.That(input.InputMode, Is.Not.EqualTo(InputMode.WaitForKey));
                Assert.That(NoticeText(), Does.Not.Contain("offers to join"), "No notice is presented for AI or no-UI.");
                Assert.That(HeroCityMarker.MarkedCity, Is.Null);
            }
        }
        finally
        {
            player.IsHuman = wasHuman;
            unity.InteractiveUI = wasInteractive;
            unity.enabled = driverWasEnabled;
        }
    }

    [UnityTest]
    public IEnumerator HeroAllyNotice_TwoSequentialHiresEachHoldOnce()
    {
        var first = new AllyHire();
        yield return QueueAllyHire(first, 1, 0);
        yield return AcceptAndName(first, "Ada");
        // Queue a second offer behind the first hire's conscription.
        var second = new AllyHire();
        yield return QueueAllyHire(second, 2, 0, waitForOffer: false);
        Assert.That(NoticeText(), Is.EqualTo("A Light Infantry unit offers to join Ada"));
        yield return null;
        input.KeyPressed?.Invoke();
        yield return WaitFor(() => unity.LastCommandId >= first.Hire.Id + 1);

        var naming = UnityUtilities.GameObjectHardFind("SolicitInputPanel").GetComponent<SolicitInput>();
        yield return WaitFor(() => naming.IsInitialized());
        yield return NameHero(naming, "Bea");
        yield return WaitFor(() => NoticeText() == "2 Light Infantry units offer to join Bea");
        Assert.That(unity.LastCommandId, Is.LessThan(second.Hire.Id), "The second notice holds independently.");
        yield return null;
        input.KeyPressed?.Invoke();
        yield return WaitFor(() => unity.LastCommandId >= second.Hire.Id + 1 && input.InputMode == InputMode.Game);
        Assert.That(first.Player.GetArmies().OfType<Hero>().Select(hero => hero.DisplayName),
            Is.SupersetOf(new[] { "Ada", "Bea" }));
        Assert.That(first.Player.GetArmies().Count, Is.EqualTo(first.Before.Length + 5));
    }

    [UnityTest]
    public IEnumerator HeroAllyNotice_OwnerCancelEndsHoldWithoutRehiring()
    {
        var setup = new AllyHire();
        yield return QueueAllyHire(setup, 1, 100);
        yield return AcceptAndName(setup, "Ada");
        yield return null;
        var owner = ActiveHireProcessor();
        Assert.That(input.KeyPressed?.GetInvocationList().Any(handler => handler.Target == owner), Is.True,
            "Fixture: the queue's own processor holds the notice.");
        Assert.That(HeroCityMarker.Owner, Is.SameAs(setup.Recruit));

        // Reset/load path: cancel the actual owner, as UnityManager.Reset does.
        owner.CancelPresentation();
        Assert.That(input.KeyPressed == null || input.KeyPressed.GetInvocationList().All(handler => handler.Target != owner), Is.True,
            "The owner's acknowledgment subscription is removed.");
        Assert.That(HeroCityMarker.MarkedCity, Is.Null, "The owner's marker is removed.");
        input.SetInputMode(InputMode.Game);
        yield return WaitFor(() => unity.LastCommandId >= setup.Hire.Id + 1);

        // Non-reexecution: neither the owner nor a fresh processor hires again.
        var fresh = new Assets.Scripts.CommandProcessors.HireHeroProcessor(manager.LoggerFactory, unity);
        Assert.That(fresh.Execute(setup.Hire), Is.EqualTo(Wism.Client.Controllers.ActionState.Succeeded));
        Assert.That(owner.Execute(setup.Hire), Is.EqualTo(Wism.Client.Controllers.ActionState.Succeeded));
        Assert.That(setup.Player.Gold, Is.EqualTo(900), "Exactly one gold debit.");
        Assert.That(setup.Player.GetArmies().OfType<Hero>().Count(hero => hero.DisplayName == "Ada"), Is.EqualTo(1));
        Assert.That(setup.Player.GetArmies().Count, Is.EqualTo(setup.Before.Length + 2), "One hero and one ally.");
        Assert.That(setup.Commands.GetLastCommand().Id, Is.EqualTo(setup.Hire.Id + 1), "No duplicate conscription.");
    }

    [UnityTest]
    public IEnumerator HeroCityMarker_NeverErasesALaterProductionOverlay()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        var overlay = MainMinimapOverlay();
        var city = Game.Current.GetCurrentPlayer().Capitol;
        var ownerA = new object();
        Assert.That(overlay.RouteDirections, Is.Null, "Fixture: no surface owns the outlines.");

        Assert.That(HeroCityMarker.Show(city, ownerA), Is.True);
        Assert.That(HeroCityMarker.MarkedCity, Is.SameAs(city));
        Assert.That(overlay.RouteDirections(city), Is.EqualTo(3));
        Assert.That(World.Current.GetCities().Where(other => other != city).All(other => overlay.RouteDirections(other) == 0), Is.True);

        System.Func<City, int> production = target => target == city ? 2 : 0;
        overlay.RouteDirections = production;
        Assert.That(HeroCityMarker.MarkedCity, Is.Null, "A replaced marker no longer claims the city.");
        HeroCityMarker.Clear(ownerA);
        Assert.That(overlay.RouteDirections, Is.SameAs(production), "Cleanup preserves the production overlay.");
        Assert.That(HeroCityMarker.Show(city, ownerA), Is.False);
        Assert.That(overlay.RouteDirections, Is.SameAs(production), "The marker never installs over another owner.");
        HeroCityMarker.ClearAny();
        Assert.That(overlay.RouteDirections, Is.SameAs(production), "Reset cleanup never erases a foreign delegate.");
        overlay.RouteDirections = null;
    }

    [UnityTest]
    public IEnumerator HeroCityMarker_OldOwnerCannotClearNewerMarker()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        var overlay = MainMinimapOverlay();
        var cities = Game.Current.GetCurrentPlayer().GetCities();
        var a = cities[0];
        var b = World.Current.GetCities().First(city => city != a);
        var ownerA = new object();
        var ownerB = new object();

        HeroCityMarker.Show(a, ownerA);
        HeroCityMarker.Show(b, ownerB);
        HeroCityMarker.Clear(ownerA);
        Assert.That(HeroCityMarker.MarkedCity, Is.SameAs(b), "The older owner's cleanup leaves the newer marker.");
        Assert.That(overlay.RouteDirections(b), Is.EqualTo(3));
        Assert.That(overlay.RouteDirections(a), Is.Zero);
        HeroCityMarker.Clear(ownerB);
        Assert.That(HeroCityMarker.MarkedCity, Is.Null);
        Assert.That(overlay.RouteDirections, Is.Null, "No stale marker after finish.");

        // After unload the marker is invalid even though nothing cleared it. Teardown reloads.
        HeroCityMarker.Show(a, ownerA);
        Assert.That(HeroCityMarker.MarkedCity, Is.SameAs(a));
        var marker = overlay.RouteDirections;
        unity.enabled = false;
        input.enabled = false;
        Game.Unload();
        Assert.That(HeroCityMarker.MarkedCity, Is.Null, "MarkedCity is invalid after Game.Unload.");
        Assert.That(HeroCityMarker.Owner, Is.Null);
        Assert.That(marker(a), Is.Zero, "The stale delegate is inert.");
        HeroCityMarker.ClearAny();
        Assert.That(overlay.RouteDirections, Is.Null);
    }

    private Assets.Scripts.CommandProcessors.HireHeroProcessor ActiveHireProcessor()
    {
        var field = typeof(UnityManager).GetField("commandProcessors",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.That(field, Is.Not.Null, "Fixture: UnityManager.commandProcessors holds the queue's processors.");
        var processors = (System.Collections.IEnumerable)field.GetValue(unity);
        return processors.OfType<Assets.Scripts.CommandProcessors.HireHeroProcessor>().Single();
    }

    private sealed class AllyHire
    {
        public Player Player;
        public Army[] Before;
        public FixedHeroOffer Recruit;
        public HireHeroCommand Hire;
        public Wism.Client.Controllers.CommandController Commands;
    }

    private IEnumerator QueueAllyHire(AllyHire setup, int allies, int price, bool waitForOffer = true)
    {
        if (waitForOffer)
        {
            yield return new WaitForLastCommand(manager.ControllerProvider);
            unity.InteractiveUI = true;
        }
        var player = Game.Current.GetCurrentPlayer();
        if (waitForOffer) player.Gold = 1000;
        var info = ModFactory.FindArmyInfo("LightInfantry");
        setup.Player = player;
        setup.Before = player.GetArmies().ToArray();
        setup.Commands = manager.ControllerProvider.CommandController;
        setup.Recruit = new FixedHeroOffer(manager.ControllerProvider.PlayerController, player)
        {
            HeroTile = player.Capitol.Tile, HeroPrice = price, HeroDisplayName = "Offered Hero",
            HeroAllies = Enumerable.Repeat(info, allies).ToList()
        };
        setup.Hire = new HireHeroCommand(manager.ControllerProvider.PlayerController, setup.Recruit);
        setup.Commands.AddCommand(setup.Recruit);
        setup.Commands.AddCommand(setup.Hire);
        if (!waitForOffer) yield break;
        if (price > 0)
        {
            var offer = UnityUtilities.GameObjectHardFind("AcceptRejectPanel").GetComponent<YesNoBox>();
            yield return WaitFor(() => offer.IsActive() && input.InputMode == InputMode.UI);
        }
        else
        {
            var naming = UnityUtilities.GameObjectHardFind("SolicitInputPanel").GetComponent<SolicitInput>();
            yield return WaitFor(() => naming.IsInitialized());
        }
    }

    private IEnumerator AcceptAndName(AllyHire setup, string name)
    {
        if (setup.Recruit.HeroPrice > 0)
        {
            var offer = UnityUtilities.GameObjectHardFind("AcceptRejectPanel").GetComponent<YesNoBox>();
            yield return PressJourneyButton(offer.GetComponentsInChildren<Button>().Single(item => item.name == "AcceptButton"));
        }
        var naming = UnityUtilities.GameObjectHardFind("SolicitInputPanel").GetComponent<SolicitInput>();
        yield return WaitFor(() => naming.IsInitialized());
        yield return NameHero(naming, name);
        yield return WaitFor(() => setup.Hire.Result != Wism.Client.Controllers.ActionState.NotStarted);
    }

    private IEnumerator NameHero(SolicitInput naming, string name)
    {
        naming.GetComponentInChildren<InputField>(true).text = name;
        yield return null;
        yield return PressJourneyButton(naming.GetComponentsInChildren<Button>(true).Single(item => item.name == "EnterButton"));
    }

    private static string NoticeText() => UnityUtilities.GameObjectHardFind("NotificationBox").GetComponent<Text>().text;
}
