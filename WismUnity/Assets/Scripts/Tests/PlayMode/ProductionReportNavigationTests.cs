using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Assets.Scripts.Managers;
using Assets.Scripts.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Wism.Client.Core;
using Wism.Client.Core.Armies;
using Wism.Client.MapObjects;
using Wism.Client.Modules;

// Production report (management mode) navigation: route arrows, in-transit units kept apart
// from current production, and minimap city clicks outside vector picking. Controls are found
// by name so this file compiles before the change.
public sealed partial class ArmyUiInputTests
{
    [UnityTest]
    public IEnumerator ProductionReport_RouteArrowsNavigateBetweenOriginAndDestination()
    {
        var player = Game.Current.GetCurrentPlayer();
        player.Gold += 1000;
        var source = player.Capitol;
        var destination = ClaimSecondProductionCity(player);
        var choice = VectorableChoice(source, destination);
        var bystander = World.Current.GetCities().First(city => city != source && city != destination);
        var info = ModFactory.FindArmyInfo(source.Barracks.GetProductionKinds()[choice].ArmyInfoName);
        Assert.That(source.Barracks.StartProduction(info, destination), Is.True, "Fixture: vector the capital to the second city.");
        var training = source.Barracks.ArmyInTraining;
        int turns = training.TurnsToProduce;
        var overlay = MainMinimapOverlay();
        var before = TerminalState();
        yield return null;

        yield return OpenProductionWithDevice(true);
        var picker = GameObject.FindGameObjectWithTag("CityProductionPanel").GetComponent<CityProduction>();
        Assert.That(picker.GetViewModel().SelectedCity.City, Is.SameAs(source));
        Assert.That(ReportButton(picker, "DestinationProductionCityButton").interactable, Is.True, "Outgoing arrow is enabled.");
        Assert.That(ReportTransitRowActive(picker), Is.False, "Nothing is in transit yet.");
        AssertRoutes(overlay, source, destination, bystander, 2, 1);

        yield return PressProductionControl(picker, "DestinationProductionCityButton");
        Assert.That(picker.GetViewModel().SelectedCity.City, Is.SameAs(destination), "Outgoing arrow opens the destination.");
        Assert.That(ReportButton(picker, "SourceProductionCityButton1").interactable, Is.True, "Incoming arrow is enabled.");
        AssertRoutes(overlay, source, destination, bystander, 0, 0);

        yield return PressProductionControl(picker, "SourceProductionCityButton1");
        Assert.That(picker.GetViewModel().SelectedCity.City, Is.SameAs(source), "Incoming arrow opens the origin.");
        AssertRoutes(overlay, source, destination, bystander, 2, 1);

        Assert.That(source.Barracks.ArmyInTraining, Is.SameAs(training));
        Assert.That(training.TurnsToProduce, Is.EqualTo(turns));
        Assert.That(training.DestinationCity, Is.SameAs(destination));
        Assert.That(TerminalState(), Is.EqualTo(before), "Navigating the report does not change game state.");
        yield return PressProductionControl(picker, "ExitButton");
        yield return WaitFor(() => !picker.gameObject.activeSelf);
    }

    [UnityTest]
    public IEnumerator ProductionReport_InTransitUnitsShownApartFromProduction()
    {
        var player = Game.Current.GetCurrentPlayer();
        var source = player.Capitol;
        var destination = ClaimSecondProductionCity(player);
        var info = ModFactory.FindArmyInfo(source.Barracks.GetProductionKinds()[0].ArmyInfoName);
        source.Barracks.StopProduction();
        source.Barracks.ArmiesToDeliver = new Queue<ArmyInTraining>(new[]
        {
            new ArmyInTraining { ArmyInfo = info, DisplayName = info.DisplayName, ProductionCity = source, DestinationCity = destination, TurnsToDeliver = 2 },
            new ArmyInTraining { ArmyInfo = info, DisplayName = info.DisplayName, ProductionCity = source, DestinationCity = destination, TurnsToDeliver = 1 }
        });
        var before = TerminalState();
        yield return null;

        yield return OpenProductionWithDevice(true);
        var picker = GameObject.FindGameObjectWithTag("CityProductionPanel").GetComponent<CityProduction>();
        Assert.That(picker.GetViewModel().SelectedCity.City, Is.SameAs(source));
        Assert.That(ReportText(picker, "ProductionCityText"), Does.EndWith(": Idle"), "Production line shows only current production.");
        Assert.That(ReportTransitRowActive(picker), Is.True);
        Assert.That(ReportText(picker, "ProductionTransitText"),
            Is.EqualTo($"In transit: none arriving / {info.DisplayName} x2 departing"));
        Assert.That(ReportButton(picker, "DestinationProductionCityButton").interactable, Is.True,
            "A delivery-only route still navigates.");
        CaptureProductionPickerVisible(picker, "production-report-transit");

        yield return PressProductionControl(picker, "NextProductionCityButton");
        Assert.That(picker.GetViewModel().SelectedCity.City, Is.SameAs(destination));
        Assert.That(ReportText(picker, "ProductionTransitText"),
            Is.EqualTo($"In transit: {info.DisplayName} x2 arriving / none departing"));

        Assert.That(source.Barracks.ArmiesToDeliver.Count, Is.EqualTo(2));
        Assert.That(TerminalState(), Is.EqualTo(before), "Viewing transit does not change delivery state.");
        yield return PressProductionControl(picker, "ExitButton");
        yield return WaitFor(() => !picker.gameObject.activeSelf);
    }

    [UnityTest]
    public IEnumerator ProductionReport_MinimapCityClickNavigatesOnlyOutsideVectorPick()
    {
        var player = Game.Current.GetCurrentPlayer();
        player.Gold += 1000;
        var source = player.Capitol;
        var destination = ClaimSecondProductionCity(player);
        var choice = VectorableChoice(source, destination);
        // The foreign city farthest from both owned cities, so the hit test cannot snap to them.
        var foreign = World.Current.GetCities().Where(city => city.Player != player && city.Tile != null && ReferenceEquals(city.Tile.City, city))
            .OrderByDescending(city => Mathf.Min(TileDistance(city, source), TileDistance(city, destination))).First();
        var before = TerminalState();
        yield return null;

        // Single-city production is not a report: minimap clicks do not switch its city.
        yield return OpenProductionWithDevice(false);
        var picker = GameObject.FindGameObjectWithTag("CityProductionPanel").GetComponent<CityProduction>();
        yield return Click(ProductionMinimapPoint(destination));
        yield return null;
        Assert.That(picker.GetViewModel().SelectedCity.City, Is.SameAs(source));
        yield return PressProductionControl(picker, "ExitButton");
        yield return WaitFor(() => !picker.gameObject.activeSelf);

        yield return OpenProductionWithDevice(true);
        yield return Click(ProductionMinimapPoint(destination));
        yield return null;
        Assert.That(picker.GetViewModel().SelectedCity.City, Is.SameAs(destination), "Owned city click navigates the report.");
        yield return Click(ProductionMinimapPoint(foreign));
        yield return null;
        Assert.That(picker.GetViewModel().SelectedCity.City, Is.SameAs(destination), "A city outside the report is ignored.");
        yield return Click(ProductionMinimapPoint(source));
        yield return null;
        Assert.That(picker.GetViewModel().SelectedCity.City, Is.SameAs(source));
        Assert.That(TerminalState(), Is.EqualTo(before), "Minimap navigation does not change game state.");

        // While choosing a vector, the same click picks the destination and does not navigate.
        yield return PressProductionControl(picker, "ArmyButton" + (choice + 1));
        yield return PressProductionControl(picker, "LocButton");
        Assert.That(picker.IsSelectingDestination(), Is.True);
        yield return Click(ProductionMinimapPoint(destination));
        yield return WaitFor(() => source.Barracks.ArmyInTraining?.DestinationCity == destination);
        yield return null;
        Assert.That(picker.IsSelectingDestination(), Is.False);
        Assert.That(picker.GetViewModel().SelectedCity.City, Is.SameAs(source), "Vector picking keeps the report on the origin.");
        yield return PressProductionControl(picker, "ExitButton");
        yield return WaitFor(() => !picker.gameObject.activeSelf);
    }

    [UnityTest]
    public IEnumerator ProductionReport_ArrowToCityNoLongerOwnedIsDisabled()
    {
        var player = Game.Current.GetCurrentPlayer();
        player.Gold += 1000;
        var source = player.Capitol;
        var destination = ClaimSecondProductionCity(player);
        var info = ModFactory.FindArmyInfo(source.Barracks.GetProductionKinds()[VectorableChoice(source, destination)].ArmyInfoName);
        Assert.That(source.Barracks.StartProduction(info, destination), Is.True);
        var enemy = Game.Current.Players.First(other => other != player);
        enemy.ClaimCity(destination);
        yield return null;

        yield return OpenProductionWithDevice(true);
        var picker = GameObject.FindGameObjectWithTag("CityProductionPanel").GetComponent<CityProduction>();
        Assert.That(picker.GetViewModel().Cities.Select(city => city.City), Has.No.Member(destination));
        var arrow = picker.GetComponentsInChildren<Button>(true).SingleOrDefault(button => button.name == "DestinationProductionCityButton");
        if (source.Barracks.ArmyInTraining?.DestinationCity == destination)
        {
            Assert.That(arrow, Is.Not.Null, "The stale outgoing route is still listed.");
            Assert.That(arrow.interactable, Is.False, "An arrow to a city outside the report is disabled.");
            arrow.onClick.Invoke();
            yield return null;
            Assert.That(picker.GetViewModel().SelectedCity.City, Is.SameAs(source), "Even a forced click cannot leave the report.");
        }
        else
        {
            Assert.That(arrow, Is.Null, "Capture cleared the vector, so no outgoing arrow is listed.");
        }
        yield return PressProductionControl(picker, "ExitButton");
        yield return WaitFor(() => !picker.gameObject.activeSelf);
    }

    private static int TileDistance(City a, City b) => Mathf.Abs(a.X - b.X) + Mathf.Abs(a.Y - b.Y);

    private static Button ReportButton(CityProduction picker, string name)
        => picker.GetComponentsInChildren<Button>(true).Single(button => button.name == name);

    private static string ReportText(CityProduction picker, string name)
        => picker.GetComponentsInChildren<Text>(true).Single(text => text.name == name).text;

    private static bool ReportTransitRowActive(CityProduction picker)
    {
        var row = picker.GetComponentsInChildren<RectTransform>(true).SingleOrDefault(rect => rect.name == "ProductionTransitRow");
        return row != null && row.gameObject.activeInHierarchy;
    }
}
