using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Assets.Scripts.Managers;
using Assets.Scripts.UI;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Wism.Client.Commands.Locations;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.Core.Boons;
using Wism.Client.MapObjects;
using Wism.Client.Modules.Infos;

public sealed partial class ArmyUiInputTests
{
    private JObject searchEligibilityBefore;
    private string searchEligibilityFault;

    [UnityTest]
    public IEnumerator SearchEligibility_ZeroMoveSoloRuinsKeyboardRejectsWithoutMutation()
    {
        yield return SearchEligibilityReject("CryptKeeper", false, false);
    }

    [UnityTest]
    public IEnumerator SearchEligibility_ZeroMoveHeroWithMovableEscortKeyboardRejectsWithoutMutation()
    {
        yield return SearchEligibilityReject("CryptKeeper", true, false);
    }

    [UnityTest]
    public IEnumerator SearchEligibility_QueuedZeroMoveRuinsRejectsAndReturnsControl()
    {
        yield return SearchEligibilityReject("CryptKeeper", false, true);
    }

    [UnityTest]
    public IEnumerator SearchEligibility_OneMoveHeroKeyboardRedeemsExactlyOnce()
    {
        yield return SearchEligibilityStage("CryptKeeper", 1, false, false);
        var site = hero.Tile.Location;
        var boon = site.Boon;
        var gold = hero.Player.Gold;
        var firstId = manager.ControllerProvider.CommandController.GetLastCommand().Id;
        yield return SearchEligibilityPressSearch();
        yield return SearchEligibilityFinish();
        var search = manager.ControllerProvider.CommandController.GetCommandsAfterId(firstId)
            .OfType<SearchRuinsCommand>().Single();
        Assert.That(search.Result, Is.EqualTo(ActionState.Succeeded));
        Assert.That(search.Boon, Is.SameAs(boon));
        Assert.That(site.Searched, Is.True);
        Assert.That(site.Boon, Is.Null);
        Assert.That(hero.IsDead, Is.False);
        Assert.That(hero.MovesRemaining, Is.Zero);
        Assert.That(hero.Player.Gold - gold, Is.EqualTo((int)boon.Result));
        Assert.That((int)boon.Result, Is.InRange(GoldBoon.MinGold, GoldBoon.MaxGold));
        yield return SearchEligibilityResponsiveAndDeselect();
        var completed = SearchEligibilitySnapshot();
        // Idle ticks must not redeem again or retain a live search command.
        yield return new WaitForFixedUpdate();
        yield return new WaitForFixedUpdate();
        Assert.That(JToken.DeepEquals(completed, SearchEligibilitySnapshot()), Is.True);
    }

    [UnityTest]
    public IEnumerator SearchEligibility_OrdinaryArmyTempleKeyboardStillBlesses()
    {
        yield return SearchEligibilityStage("TempleDog", 1, false, true);
        var visitor = Game.Current.GetSelectedArmies().Single();
        var site = visitor.Tile.Location;
        var strength = visitor.Strength;
        var moves = visitor.MovesRemaining;
        var random = JObject.FromObject(Game.Current.Snapshot().Random);
        var firstId = manager.ControllerProvider.CommandController.GetLastCommand().Id;
        Assert.That(visitor is Hero, Is.False);
        yield return SearchEligibilityPressSearch();
        yield return SearchEligibilityFinish();
        var search = manager.ControllerProvider.CommandController.GetCommandsAfterId(firstId)
            .OfType<SearchTempleCommand>().Single();
        Assert.That(search.Result, Is.EqualTo(ActionState.Succeeded));
        Assert.That(visitor.BlessedAt.Count(location => ReferenceEquals(location, site)), Is.EqualTo(1));
        Assert.That(visitor.Strength, Is.EqualTo(System.Math.Min(Army.MaxStrength, strength + 1)));
        Assert.That(visitor.MovesRemaining, Is.EqualTo(moves));
        Assert.That(JToken.DeepEquals(random, JObject.FromObject(Game.Current.Snapshot().Random)), Is.True);
        yield return SearchEligibilityResponsiveAndDeselect();
    }

    private IEnumerator SearchEligibilityReject(string siteName, bool withEscort, bool directQueue)
    {
        yield return SearchEligibilityStage(siteName, 0, withEscort, false);
        var site = hero.Tile.Location;
        var boon = site.Boon;
        var commands = manager.ControllerProvider.CommandController;
        var firstId = commands.GetLastCommand().Id;
        searchEligibilityFault = null;
        Application.logMessageReceived += SearchEligibilityStopOnException;
        try
        {
            if (directQueue)
            {
                // Deliberately bypass UI eligibility, not the real native processor/queue.
                commands.AddCommand(new SearchRuinsCommand(manager.ControllerProvider.LocationController,
                    Game.Current.GetSelectedArmies(), site));
                Assert.That(commands.GetCommandsAfterId(firstId).OfType<SearchRuinsCommand>().Count(),
                    Is.EqualTo(1), "Fixture must enqueue the ineligible search");
            }
            else yield return SearchEligibilityPressSearch();

            yield return SearchEligibilityFinish();
            var searches = commands.GetCommandsAfterId(firstId).OfType<SearchRuinsCommand>().ToArray();
            Assert.That(searches.Length, Is.LessThanOrEqualTo(1));
            foreach (var search in searches)
            {
                Assert.That(unity.LastCommandId, Is.GreaterThanOrEqualTo(search.Id));
                Assert.That(search.Result, Is.Not.EqualTo(ActionState.Succeeded));
            }
            if (searches.Length == 0)
                Assert.That(GameObject.FindGameObjectWithTag("NotificationBox").GetComponent<Text>().text,
                    Is.Not.Empty, "A rejected keyboard search must give visible feedback");
            Assert.That(site.Searched, Is.False);
            Assert.That(site.Boon, Is.SameAs(boon));
            Assert.That(boon.Result, Is.Null);
            Assert.That(hero.IsDead, Is.False);
            Assert.That(hero.MovesRemaining, Is.Zero);
            yield return SearchEligibilityResponsiveAndDeselect();
            Assert.That(JToken.DeepEquals(searchEligibilityBefore, SearchEligibilitySnapshot()), Is.True,
                "Rejected search must preserve the full core snapshot/RNG after selection is cleared; only Timestamp is excluded");
            TestContext.WriteLine("SEARCH_REJECTION site=" + site.ShortName + " hero=" + hero.Id +
                " withEscort=" + withEscort + " directQueue=" + directQueue +
                " searches=" + searches.Length + " lastProcessed=" + unity.LastCommandId);
        }
        finally
        {
            Application.logMessageReceived -= SearchEligibilityStopOnException;
            InputSystem.QueueStateEvent(keyboard, new KeyboardState());
        }
    }

    private IEnumerator SearchEligibilityStage(string siteName, int moves, bool withEscort, bool ordinaryOnly)
    {
        searchEligibilityFault = null;
        yield return WaitFor(SearchEligibilityQueueEmpty);
        Assert.That(Game.Current.ArmiesSelected(), Is.False);
        // Native TestWorld contains CryptKeeper (Tomb), not the mod-only Stonehenge entry.
        // Tomb uses SearchRuinsCommand/Processor; this is not an Illuria save replay.
        var locations = World.Current.GetLocations();
        var matches = locations.Where(location => location.ShortName == siteName).ToArray();
        Assert.That(matches.Length, Is.EqualTo(1), "Expected native scene site " + siteName +
            "; actual: " + string.Join(",", locations.Select(location => location.ShortName + ":" + location.Kind)));
        var site = matches[0];
        Assert.That(site.Kind, Is.EqualTo(ordinaryOnly ? "Temple" : "Tomb"));
        Assert.That(site.Tile.GetAllArmies(), Is.Empty);
        site.Searched = false;
        site.Monster = null;
        site.Boon = ordinaryOnly ? null : new GoldBoon();
        var selected = new List<Army>();
        if (withEscort || ordinaryOnly)
        {
            var escort = hero.Player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), site.Tile);
            Assert.That(escort.Tile, Is.SameAs(site.Tile));
            Assert.That(escort.MovesRemaining, Is.GreaterThan(0));
            selected.Add(escort);
        }
        if (!ordinaryOnly)
        {
            hero.Tile.RemoveArmies(new List<Army> { hero });
            site.Tile.AddArmy(hero);
            hero.MovesRemaining = moves;
            selected.Add(hero);
        }
        unity.InteractiveUI = true;
        manager.SelectArmies(selected);
        yield return WaitFor(() => SearchEligibilityQueueEmpty() && Game.Current.ArmiesSelected());
        Assert.That(Game.Current.GetSelectedArmies(), Is.EquivalentTo(selected));
        // Native selection sorts the stack. Establish its normal deselected ordering before the oracle.
        manager.DeselectArmies();
        yield return WaitFor(() => SearchEligibilityQueueEmpty() && !Game.Current.ArmiesSelected());
        searchEligibilityBefore = SearchEligibilitySnapshot();
        manager.SelectArmies(selected);
        yield return WaitFor(() => SearchEligibilityQueueEmpty() && Game.Current.ArmiesSelected());
        Assert.That(Game.Current.GetSelectedArmies(), Is.EquivalentTo(selected));
        Assert.That(input.InputMode, Is.EqualTo(InputMode.Game));
        GameObject.FindGameObjectWithTag("NotificationBox").GetComponent<NotificationBox>().ClearNotification();
    }

    private IEnumerator SearchEligibilityPressSearch()
    {
        InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.Z));
        yield return null;
        InputSystem.QueueStateEvent(keyboard, new KeyboardState());
        yield return null;
    }

    private IEnumerator SearchEligibilityFinish()
    {
        var deadline = Time.realtimeSinceStartup + 8f;
        while (searchEligibilityFault == null && Time.realtimeSinceStartup < deadline &&
            (!SearchEligibilityQueueEmpty() || input.InputMode != InputMode.Game))
        {
            // Acknowledge through the native input event, without depending on a particular frame/stage.
            if (input.InputMode == InputMode.WaitForKey) input.KeyPressed?.Invoke();
            yield return null;
        }
        Assert.That(searchEligibilityFault, Is.Null, "Native search threw; its original Unity log is retained");
        Assert.That(SearchEligibilityQueueEmpty(), Is.True, "Search must terminate, not retry forever");
        Assert.That(input.InputMode, Is.EqualTo(InputMode.Game));
        Assert.That(input.CanAcceptGameplayInput, Is.True);
    }

    private IEnumerator SearchEligibilityResponsiveAndDeselect()
    {
        unity.GameMenu.Open();
        Assert.That(unity.GameMenu.IsOpen, Is.True, "Normal menu must remain usable after search");
        unity.GameMenu.Cancel();
        Assert.That(unity.GameMenu.IsOpen, Is.False);
        Assert.That(input.InputMode, Is.EqualTo(InputMode.Game));
        if (Game.Current.ArmiesSelected()) manager.DeselectArmies();
        yield return WaitFor(() => SearchEligibilityQueueEmpty() && !Game.Current.ArmiesSelected());
        Assert.That(Game.Current.GameState, Is.EqualTo(GameState.Ready));
    }

    private bool SearchEligibilityQueueEmpty() =>
        !manager.ControllerProvider.CommandController.CommandExists(unity.LastCommandId + 1);

    private static JObject SearchEligibilitySnapshot()
    {
        var snapshot = JObject.FromObject(Game.Current.Snapshot());
        snapshot.Remove("Timestamp");
        return snapshot;
    }

    private void SearchEligibilityStopOnException(string message, string stack, LogType kind)
    {
        if (kind != LogType.Exception) return;
        searchEligibilityFault = message;
        // Stop only this fixture's loop to avoid flooding baseline-red evidence. Do not suppress the log.
        unity.enabled = false;
    }
}
