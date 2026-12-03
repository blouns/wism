using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Assets.Scripts.Managers;
using Assets.Scripts.UI;
using Assets.Tests.PlayMode;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Wism.Client.Core;
using Wism.Client.MapObjects;

// Information panel context across a turn handoff: a city the human inspected must not stay
// on the panel for the next (AI) player, and the stale selected-army box must not be read
// during a simulated AI selection. The native driver is paused only for that segment;
// InformationUpdate still runs normally. This is not an end-to-end AI-turn witness.
public sealed partial class ArmyUiInputTests
{
    [UnityTest]
    public IEnumerator InformationContext_InspectedCityDoesNotLeakIntoNextPlayersTurn()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        unity.InteractiveUI = true;
        var human = Game.Current.GetCurrentPlayer();
        var capital = human.Capitol;
        var inspected = capital.GetTiles().First(tile => !tile.HasAnyArmies());
        var other = Game.Current.Players.First(player => player != human && !player.IsDead);
        int humanIndex = Game.Current.Players.IndexOf(human);
        int otherIndex = Game.Current.Players.IndexOf(other);
        bool otherWasHuman = other.IsHuman;

        // Deliberate inspection during the human turn shows the city and is kept.
        yield return Click(ScreenPoint(inspected));
        for (int frame = 0; frame < 3; frame++) yield return null;
        Assert.That(InfoLabel(2), Is.EqualTo("City:"));
        Assert.That(InfoValue(2), Is.EqualTo(capital.DisplayName));
        Assert.That(InfoValue(1), Is.EqualTo(human.Clan.DisplayName));

        Assert.That(Game.Current.GameState, Is.EqualTo(GameState.Ready), "Fixture: inspection leaves an idle game.");
        Assert.That(Game.Current.ArmiesSelected(), Is.False);
        Assert.That(input.EndTurnPending, Is.False);
        bool driverWasEnabled = unity.enabled;
        var originalInputMode = input.GetInputMode();
        var lastQueuedCommand = manager.ControllerProvider.CommandController.GetLastCommand();
        int lastExecutedId = unity.LastCommandId;

        try
        {
            // Pause generation AND queued task execution before exposing an AI current player.
            unity.enabled = false;
            // Simulated handoff; no EndTurn command or native AI loop is invoked.
            Assert.That(input.TryBeginEndTurn(), Is.True);
            SetCurrentPlayerIndex(otherIndex);
            other.IsHuman = false;
            for (int frame = 0; frame < 3; frame++) yield return null;
            Assert.That(InfoValue(2), Is.Not.EqualTo(capital.DisplayName), "The human's inspected city must not linger.");
            Assert.That(InfoValue(1), Is.EqualTo(other.Clan.DisplayName), "The panel shows the active clan's own context.");

            // An AI selection must not read the stale selected-army box at the inspected city.
            var aiHero = other.HireHero(other.Capitol.Tile);
            Game.Current.SelectArmies(new List<Army> { aiHero });
            Assert.That(Game.Current.GameState, Is.EqualTo(GameState.SelectedArmy),
                "Explicit fixture selection reached SelectedArmy without queued execution.");
            for (int frame = 0; frame < 3; frame++) yield return null;
            Assert.That(InfoValue(2), Is.Not.EqualTo(capital.DisplayName), "The stale box position is not adopted.");
            Assert.That(!(InfoLabel(2) == "City:" && InfoValue(7) == human.Clan.DisplayName && InfoValue(1) == other.Clan.DisplayName),
                Is.True, "No mixed active-clan / previous-city context.");
            Game.Current.DeselectArmies();
            yield return null;
            Assert.That(unity.enabled, Is.False, "The native driver stays paused throughout the simulation.");
            Assert.That(manager.ControllerProvider.CommandController.GetLastCommand(), Is.SameAs(lastQueuedCommand),
                "The simulated segment must not append commands.");
            Assert.That(unity.LastCommandId, Is.EqualTo(lastExecutedId),
                "The simulated segment must not execute queued commands.");
        }
        finally
        {
            try
            {
                // Also undo fixture selection if an assertion failed before normal deselection.
                Game.Current.DeselectArmies();
            }
            finally
            {
                try
                {
                    other.IsHuman = otherWasHuman;
                    SetCurrentPlayerIndex(humanIndex);
                    input.CompleteEndTurn();
                    input.SetInputMode(originalInputMode);
                }
                finally
                {
                    unity.enabled = driverWasEnabled;
                }
            }
        }

        // Back on the human turn, a fresh inspection works and persists.
        for (int frame = 0; frame < 2; frame++) yield return null;
        yield return Click(ScreenPoint(inspected));
        for (int frame = 0; frame < 3; frame++) yield return null;
        Assert.That(InfoValue(2), Is.EqualTo(capital.DisplayName));
        Assert.That(InfoValue(1), Is.EqualTo(human.Clan.DisplayName));
    }

    // Test-only turn handoff without running AI: the index is internal to the core.
    private static void SetCurrentPlayerIndex(int index)
    {
        var property = typeof(Game).GetProperty("CurrentPlayerIndex", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        Assert.That(property, Is.Not.Null, "Fixture: Game.CurrentPlayerIndex is required.");
        property.SetValue(Game.Current, index);
    }

    private static Transform InformationPanelRoot()
        => Object.FindObjectOfType<InformationUpdate>().transform;

    private static string InfoLabel(int number) => InformationPanelRoot().Find("Label" + number).GetComponent<Text>().text;

    private static string InfoValue(int number) => InformationPanelRoot().Find("Value" + number).GetComponent<Text>().text;
}
