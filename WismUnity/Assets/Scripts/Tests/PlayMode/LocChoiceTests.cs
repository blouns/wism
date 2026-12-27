using System.Collections;
using System.Collections.Generic;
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
using Wism.Client.MapObjects;

// Loc returns input to the map, so the game menu can open while a destination is still being chosen.
// Orders that would strand the choice are refused, and the Loc button reads "Back" only while one is pending.
public sealed partial class ArmyUiInputTests
{
    private const string LocPendingReason = "Finish or cancel Loc first";

    [UnityTest]
    public IEnumerator EndTurnDuringLoc_MenuRefusesThenWorksAfterEscape()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        CreateUiRoutingCity("Other City", "LightInfantry");
        var player = Game.Current.GetCurrentPlayer();
        var picker = BeginLoc();
        yield return AssertEndTurnRefusedDuringLoc(picker);

        yield return PressJourneyKey(Key.Escape);
        Assert.That(picker.IsSelectingDestination(), Is.False);
        Assert.That(unity.ProductionMode, Is.EqualTo(ProductionMode.CitySelected));
        yield return AssertMenuEndsTurn(picker, player);
    }

    [UnityTest]
    public IEnumerator EndTurnDuringLoc_MenuRefusesThenWorksAfterBack()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        CreateUiRoutingCity("Other City", "LightInfantry");
        var player = Game.Current.GetCurrentPlayer();
        var picker = BeginLoc();
        yield return AssertEndTurnRefusedDuringLoc(picker);

        ClickProductionButton(picker, "LocButton"); // Back
        Assert.That(picker.IsSelectingDestination(), Is.False);
        yield return AssertMenuEndsTurn(picker, player);
    }

    [UnityTest]
    public IEnumerator EndTurnDuringLoc_RefusalKeepsTheChoiceAndTheExistingRoute()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        var player = Game.Current.GetCurrentPlayer();
        var destination = CreateUiRoutingCity("Other City", "LightInfantry");
        player.Gold = 1000;
        var picker = BeginLoc();
        picker.SelectDestination(destination);
        yield return new WaitForLastCommand(manager.ControllerProvider);
        var training = player.Capitol.Barracks.ArmyInTraining;
        Assert.That(training, Is.Not.Null);
        Assert.That(training.DestinationCity, Is.SameAs(destination));

        // Choosing again: the refusal must not cancel this choice or the route already ordered.
        ClickProductionButton(picker, "ArmyButton1");
        ClickProductionButton(picker, "LocButton");
        yield return AssertEndTurnRefusedDuringLoc(picker);
        Assert.That(player.Capitol.Barracks.ArmyInTraining, Is.SameAs(training));
        Assert.That(training.DestinationCity, Is.SameAs(destination));

        picker.SelectDestination(destination);
        Assert.That(picker.IsSelectingDestination(), Is.False, "The choice can still be finished.");
        yield return new WaitForLastCommand(manager.ControllerProvider);
        yield return AssertMenuEndsTurn(picker, player);
    }

    [UnityTest]
    public IEnumerator EndTurnDuringLoc_OtherProductionModesDoNotBlockIt()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        foreach (var mode in new[] { ProductionMode.None, ProductionMode.SelectCity, ProductionMode.CitySelected })
        {
            unity.ProductionMode = mode;
            Assert.That(input.GameplayActionUnavailableReason(GameplayAction.EndTurn), Is.Null, mode.ToString());
        }
        unity.ProductionMode = ProductionMode.None;
    }

    // Finished campaigns and other players' turns keep their own reasons.
    [UnityTest]
    public IEnumerator EndTurnDuringLoc_NeverHidesAStrongerReason()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        unity.enabled = false;
        input.enabled = false;
        var player = Game.Current.GetCurrentPlayer();
        var state = typeof(Game).GetProperty(nameof(Game.GameState));
        var original = Game.Current.GameState;
        try
        {
            unity.ProductionMode = ProductionMode.SelectDestination;
            Assert.That(input.GameplayActionUnavailableReason(GameplayAction.EndTurn), Is.EqualTo(LocPendingReason));
            player.IsHuman = false;
            Assert.That(input.GameplayActionUnavailableReason(GameplayAction.EndTurn), Is.EqualTo("Human turn required"));
            player.IsHuman = true;
            state.SetValue(Game.Current, GameState.GameOver);
            Assert.That(input.GameplayActionUnavailableReason(GameplayAction.EndTurn),
                Is.EqualTo("Human turn required"));
        }
        finally
        {
            state.SetValue(Game.Current, original);
            player.IsHuman = true;
            unity.ProductionMode = ProductionMode.None;
        }
    }

    private CityProduction BeginLoc()
    {
        OpenProductionPicker(false);
        var picker = GameObject.FindGameObjectWithTag("CityProductionPanel").GetComponent<CityProduction>();
        ClickProductionButton(picker, "ArmyButton1");
        ClickProductionButton(picker, "LocButton");
        return picker;
    }

    // The player's route: F10, Orders, End Turn. Then the same order without the menu.
    private IEnumerator AssertEndTurnRefusedDuringLoc(CityProduction picker)
    {
        Assert.That(picker.IsSelectingDestination(), Is.True);
        Assert.That(input.InputMode, Is.EqualTo(InputMode.Game));
        var commands = manager.ControllerProvider.CommandController;
        int count = commands.GetCommands().Count();
        var player = Game.Current.GetCurrentPlayer();
        var before = TerminalState();
        var selected = State();

        yield return PressJourneyKey(Key.F10);
        Assert.That(unity.GameMenu.IsOpen, Is.True);
        yield return Click(MenuPoint("OpenOrdersMenu"));
        var button = MenuButton("ActionEndTurn");
        var label = button.GetComponentInChildren<Text>();
        Assert.That(button.interactable, Is.False);
        Assert.That(label.text, Is.EqualTo("End Turn\n" + LocPendingReason));
        AssertTextFits(label);
        yield return Click(MenuPoint("ActionEndTurn"));
        Assert.That(unity.GameMenu.IsOpen, Is.True, "A disabled order does nothing.");
        unity.GameMenu.Close();

        Assert.That(input.InputMode, Is.EqualTo(InputMode.Game));
        Assert.That(input.TryExecuteGameplayAction(GameplayAction.EndTurn), Is.False);
        yield return null;
        yield return null;

        Assert.That(commands.GetCommands().Count(), Is.EqualTo(count), "Nothing was queued.");
        Assert.That(input.EndTurnPending, Is.False);
        Assert.That(Game.Current.GetCurrentPlayer(), Is.SameAs(player));
        Assert.That(TerminalState(), Is.EqualTo(before));
        Assert.That(State(), Is.EqualTo(selected));
        Assert.That(picker.gameObject.activeInHierarchy, Is.True);
        Assert.That(picker.IsSelectingDestination(), Is.True, "The choice is still open.");
        Assert.That(unity.ProductionMode, Is.EqualTo(ProductionMode.SelectDestination));
    }

    private IEnumerator AssertMenuEndsTurn(CityProduction picker, Player player)
    {
        picker.OnExitClick();
        Assert.That(input.InputMode, Is.EqualTo(InputMode.Game));
        yield return null;
        yield return Click(MenuPoint("OpenOrdersMenu"));
        Assert.That(MenuButton("ActionEndTurn").interactable, Is.True);
        Assert.That(MenuButton("ActionEndTurn").GetComponentInChildren<Text>().text, Is.EqualTo("End Turn"));
        yield return Click(MenuPoint("ActionEndTurn"));
        yield return WaitFor(() => Game.Current.GetCurrentPlayer() != player);
        Assert.That(unity.GameMenu.IsOpen, Is.False);
    }

    [UnityTest]
    public IEnumerator OrdersDuringLoc_NextArmyRefusedThenWorksAfterEscape()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        CreateUiRoutingCity("Other City", "LightInfantry");
        var picker = BeginLoc();
        yield return AssertOrderRefusedDuringLoc(picker, GameplayAction.NextArmy, "Next Army");

        yield return PressJourneyKey(Key.Escape);
        AssertLocEnded(picker);
        picker.OnExitClick();
        yield return null;
        yield return Click(MenuPoint("OpenOrdersMenu"));
        Assert.That(MenuButton("ActionNextArmy").interactable, Is.True);
        yield return Click(MenuPoint("ActionNextArmy"));
        yield return WaitFor(() => Game.Current.ArmiesSelected());
    }

    [UnityTest]
    public IEnumerator OrdersDuringLoc_ProductionRefusedThenWorksAfterBack()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        CreateUiRoutingCity("Other City", "LightInfantry");
        var picker = BeginLoc();
        yield return AssertOrderRefusedDuringLoc(picker, GameplayAction.Production, "Production");

        ClickProductionButton(picker, "LocButton"); // Back
        AssertLocEnded(picker);
        picker.OnExitClick();
        yield return null;
        yield return Click(MenuPoint("OpenOrdersMenu"));
        Assert.That(MenuButton("ActionProduction").interactable, Is.True);
        yield return Click(MenuPoint("ActionProduction"));
        Assert.That(unity.ProductionMode, Is.EqualTo(ProductionMode.SelectCity));
        unity.ProductionMode = ProductionMode.None;
    }

    [UnityTest]
    public IEnumerator OrdersDuringLoc_RefusalKeepsTheExistingRouteAndSelection()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        var player = Game.Current.GetCurrentPlayer();
        var destination = CreateUiRoutingCity("Other City", "LightInfantry");
        player.Gold = 1000;
        var picker = BeginLoc();
        picker.SelectDestination(destination);
        yield return new WaitForLastCommand(manager.ControllerProvider);
        var training = player.Capitol.Barracks.ArmyInTraining;
        Assert.That(training?.DestinationCity, Is.SameAs(destination));
        ClickProductionButton(picker, "ArmyButton1");
        ClickProductionButton(picker, "LocButton");
        // Stands in for the army that stays selected after it captures a city.
        Game.Current.SelectArmies(new List<Army> { hero });

        yield return AssertOrderRefusedDuringLoc(picker, GameplayAction.NextArmy, "Next Army");
        yield return AssertOrderRefusedDuringLoc(picker, GameplayAction.Production, "Production");
        Assert.That(Game.Current.GetSelectedArmies(), Is.EqualTo(new[] { hero }));
        Assert.That(player.Capitol.Barracks.ArmyInTraining, Is.SameAs(training));
        Assert.That(training.DestinationCity, Is.SameAs(destination));

        Game.Current.DeselectArmies();
        picker.SelectDestination(destination);
        Assert.That(picker.IsSelectingDestination(), Is.False, "The choice can still be finished.");
        yield return new WaitForLastCommand(manager.ControllerProvider);
        picker.OnExitClick();
    }

    // Owned Cities already ends the choice, so it stays available.
    [UnityTest]
    public IEnumerator OrdersDuringLoc_OwnedCitiesEndsTheChoice()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        CreateUiRoutingCity("Other City", "LightInfantry");
        var picker = BeginLoc();
        Assert.That(LocOverlay().ColorOverride, Is.Not.Null);
        int count = manager.ControllerProvider.CommandController.GetCommands().Count();
        var before = TerminalState();

        yield return PressJourneyKey(Key.F10);
        yield return Click(MenuPoint("OpenOrdersMenu"));
        Assert.That(MenuButton("ActionManageProduction").interactable, Is.True);
        yield return Click(MenuPoint("ActionManageProduction"));
        AssertLocEnded(picker);
        Assert.That(picker.GetPanelMode(), Is.EqualTo(ProductionPanelMode.Management));
        Assert.That(manager.ControllerProvider.CommandController.GetCommands().Count(), Is.EqualTo(count));
        Assert.That(TerminalState(), Is.EqualTo(before));
        picker.OnExitClick();
    }

    [UnityTest]
    public IEnumerator OrdersDuringLoc_NextArmyStillLeavesTheOrdinaryCityPicker()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        unity.ProductionMode = ProductionMode.SelectCity;
        Assert.That(input.GameplayActionUnavailableReason(GameplayAction.NextArmy), Is.Null);
        Assert.That(input.GameplayActionUnavailableReason(GameplayAction.Production), Is.Null);
        Assert.That(input.TryExecuteGameplayAction(GameplayAction.NextArmy), Is.True);
        Assert.That(unity.ProductionMode, Is.EqualTo(ProductionMode.None));
        yield return WaitFor(() => Game.Current.ArmiesSelected());
    }

    private IEnumerator AssertOrderRefusedDuringLoc(CityProduction picker, GameplayAction action, string name)
    {
        Assert.That(picker.IsSelectingDestination(), Is.True);
        var commands = manager.ControllerProvider.CommandController;
        int count = commands.GetCommands().Count();
        var before = TerminalState();
        var selected = State();
        var tint = LocOverlay().ColorOverride;
        Assert.That(tint, Is.Not.Null);

        yield return PressJourneyKey(Key.F10);
        yield return Click(MenuPoint("OpenOrdersMenu"));
        var button = MenuButton("Action" + action);
        var label = button.GetComponentInChildren<Text>();
        Assert.That(button.interactable, Is.False, name);
        Assert.That(label.text, Is.EqualTo(name + "\n" + LocPendingReason));
        AssertTextFits(label);
        yield return Click(MenuPoint("Action" + action));
        Assert.That(unity.GameMenu.IsOpen, Is.True, "A disabled order does nothing.");
        unity.GameMenu.Close();
        Assert.That(input.TryExecuteGameplayAction(action), Is.False, name);
        yield return null;
        yield return null;

        Assert.That(commands.GetCommands().Count(), Is.EqualTo(count), "Nothing was queued.");
        Assert.That(TerminalState(), Is.EqualTo(before));
        Assert.That(State(), Is.EqualTo(selected));
        Assert.That(picker.IsSelectingDestination(), Is.True, "The choice is still open.");
        Assert.That(unity.ProductionMode, Is.EqualTo(ProductionMode.SelectDestination));
        Assert.That(input.InputMode, Is.EqualTo(InputMode.Game));
        Assert.That(LocOverlay().ColorOverride, Is.EqualTo(tint), "The minimap still marks the choices.");
    }

    private void AssertLocEnded(CityProduction picker)
    {
        Assert.That(picker.IsSelectingDestination(), Is.False);
        Assert.That(unity.ProductionMode, Is.EqualTo(ProductionMode.CitySelected));
        Assert.That(input.InputMode, Is.EqualTo(InputMode.UI));
        Assert.That(LocOverlay().ColorOverride, Is.Null);
    }

    private static MinimapCityOverlay LocOverlay() =>
        GameObject.Find("Minimap").GetComponentInChildren<MinimapCityOverlay>();

    [UnityTest]
    public IEnumerator LocLabel_OwnedCitiesFromTheMenuResetsItEveryTime()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        CreateUiRoutingCity("Other City", "LightInfantry");
        var player = Game.Current.GetCurrentPlayer();
        var picker = BeginLoc();
        AssertLocChoice(picker, true);
        var before = TerminalState();
        int count = manager.ControllerProvider.CommandController.GetCommands().Count();

        // The first round leaves single-city production; the others switch within Owned Cities.
        for (int round = 0; round < 3; round++)
        {
            yield return PressJourneyKey(Key.F10);
            yield return Click(MenuPoint("OpenOrdersMenu"));
            yield return Click(MenuPoint("ActionManageProduction"));
            Assert.That(picker.GetPanelMode(), Is.EqualTo(ProductionPanelMode.Management));
            Assert.That(picker.GetViewModel().SelectedCity.City, Is.SameAs(player.Capitol));
            AssertLocChoice(picker, false);

            ClickProductionButton(picker, "ArmyButton1");
            AssertLocChoice(picker, false);
            ClickProductionButton(picker, "LocButton");
            AssertLocChoice(picker, true);
        }

        ClickProductionButton(picker, "LocButton"); // Back
        AssertLocChoice(picker, false);
        Assert.That(TerminalState(), Is.EqualTo(before));
        Assert.That(manager.ControllerProvider.CommandController.GetCommands().Count(), Is.EqualTo(count));
        picker.OnExitClick();
    }

    [UnityTest]
    public IEnumerator LocLabel_SwitchingKeepsTheExistingRouteAndSelectedCity()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        var player = Game.Current.GetCurrentPlayer();
        var destination = CreateUiRoutingCity("Other City", "LightInfantry");
        player.Gold = 1000;
        var picker = BeginLoc();
        picker.SelectDestination(destination);
        yield return new WaitForLastCommand(manager.ControllerProvider);
        AssertLocChoice(picker, false);
        var training = player.Capitol.Barracks.ArmyInTraining;
        Assert.That(training?.DestinationCity, Is.SameAs(destination));

        ClickProductionButton(picker, "ArmyButton1");
        ClickProductionButton(picker, "LocButton");
        yield return PressJourneyKey(Key.F10);
        yield return Click(MenuPoint("OpenOrdersMenu"));
        yield return Click(MenuPoint("ActionManageProduction"));
        AssertLocChoice(picker, false);
        Assert.That(player.Capitol.Barracks.ArmyInTraining, Is.SameAs(training));
        Assert.That(training.DestinationCity, Is.SameAs(destination));

        ClickProductionButton(picker, "NextProductionCityButton");
        Assert.That(picker.GetViewModel().SelectedCity.City, Is.SameAs(destination));
        AssertLocChoice(picker, false);
        picker.OnExitClick();
    }

    [UnityTest]
    public IEnumerator LocLabel_InitialOpeningAndNormalBack()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        CreateUiRoutingCity("Other City", "LightInfantry");
        foreach (var management in new[] { false, true })
        {
            OpenProductionPicker(management);
            var picker = GameObject.FindGameObjectWithTag("CityProductionPanel").GetComponent<CityProduction>();
            Assert.That(LocLabel(picker), Is.EqualTo("Loc"));
            ClickProductionButton(picker, "ArmyButton1");
            ClickProductionButton(picker, "LocButton");
            AssertLocChoice(picker, true);
            ClickProductionButton(picker, "LocButton"); // Back
            AssertLocChoice(picker, false);
            picker.OnExitClick();
        }
    }

    // Everything that says whether a choice is pending must agree.
    private void AssertLocChoice(CityProduction picker, bool pending)
    {
        Assert.That(picker.IsSelectingDestination(), Is.EqualTo(pending));
        Assert.That(LocLabel(picker), Is.EqualTo(pending ? "Back" : "Loc"));
        Assert.That(LocOverlay().ColorOverride != null, Is.EqualTo(pending), "Minimap tint");
        Assert.That(unity.ProductionMode, Is.EqualTo(pending ? ProductionMode.SelectDestination : ProductionMode.CitySelected));
        Assert.That(input.InputMode, Is.EqualTo(pending ? InputMode.Game : InputMode.UI));
    }

    private static string LocLabel(CityProduction picker) =>
        picker.GetComponentsInChildren<Button>(true).Single(button => button.name == "LocButton")
            .GetComponentInChildren<Text>(true).text;
}
