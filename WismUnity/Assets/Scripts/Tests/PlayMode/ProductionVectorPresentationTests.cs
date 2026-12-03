using System.Collections;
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
using Wism.Client.Modules.Infos;

// Mini-production vector presentation: " - Loc" for an actual outgoing vector, and origin
// yellow (route bit 2) / destination white (route bit 1) on the main minimap while the
// production panel is open. Uses only APIs that exist before the change.
public sealed partial class ArmyUiInputTests
{
    [UnityTest]
    public IEnumerator MiniProductionVector_LocIndicatorAndMinimapFollowTheVector()
    {
        var player = Game.Current.GetCurrentPlayer();
        player.Gold += 1000;
        var source = player.Capitol;
        var destination = ClaimSecondProductionCity(player);
        var choice = VectorableChoice(source, destination);
        var bystander = World.Current.GetCities().First(city => city != source && city != destination);
        var overlay = MainMinimapOverlay();
        yield return null;

        // Local production: no indicator, no outlines.
        yield return OpenProductionWithDevice(false);
        var picker = GameObject.FindGameObjectWithTag("CityProductionPanel").GetComponent<CityProduction>();
        yield return PressProductionControl(picker, "ArmyButton" + (choice + 1));
        yield return PressProductionControl(picker, "ProdButton");
        yield return WaitFor(() => source.Barracks.ProducingArmy() && !picker.gameObject.activeSelf);
        Assert.That(source.Barracks.ArmyInTraining.DestinationCity, Is.Null);
        Assert.That(overlay.RouteDirections, Is.Null, "A closed panel leaves no route outlines.");
        yield return OpenProductionWithDevice(false);
        Assert.That(TurnsText(picker), Does.Not.Contain("Loc"), "Local production has no vector indicator.");
        AssertRoutes(overlay, source, destination, bystander, 0, 0);

        // Choosing Loc and then cancelling changes nothing.
        yield return PressProductionControl(picker, "ArmyButton" + (choice + 1));
        yield return PressProductionControl(picker, "LocButton");
        Assert.That(picker.IsSelectingDestination(), Is.True);
        yield return PressProductionControl(picker, "LocButton");
        Assert.That(picker.IsSelectingDestination(), Is.False);
        yield return null;
        Assert.That(TurnsText(picker), Does.Not.Contain("Loc"));
        AssertRoutes(overlay, source, destination, bystander, 0, 0);

        // Choosing a destination shows the indicator and outlines at once, without reopening.
        yield return PressProductionControl(picker, "LocButton");
        picker.SelectDestination(destination);
        yield return WaitFor(() => source.Barracks.ArmyInTraining?.DestinationCity == destination);
        yield return null;
        Assert.That(picker.gameObject.activeSelf, Is.True);
        Assert.That(TurnsText(picker), Does.EndWith(" - Loc"));
        AssertRoutes(overlay, source, destination, bystander, 2, 1);
        CaptureProductionPickerVisible(picker, "mini-production-vector");

        // Closing clears; reopening restores from the live vector.
        yield return PressProductionControl(picker, "ExitButton");
        yield return WaitFor(() => !picker.gameObject.activeSelf);
        Assert.That(overlay.RouteDirections, Is.Null, "Closing the panel removes its outlines.");
        yield return OpenProductionWithDevice(false);
        Assert.That(TurnsText(picker), Does.EndWith(" - Loc"));
        AssertRoutes(overlay, source, destination, bystander, 2, 1);

        // Stopping removes the vector, the indicator and the outlines immediately.
        yield return PressProductionControl(picker, "StopButton");
        yield return WaitFor(() => !source.Barracks.ProducingArmy());
        yield return null;
        Assert.That(TurnsText(picker), Does.Not.Contain("Loc"));
        AssertRoutes(overlay, source, destination, bystander, 0, 0);
        yield return PressProductionControl(picker, "ExitButton");
        yield return WaitFor(() => !picker.gameObject.activeSelf);
        Assert.That(overlay.RouteDirections, Is.Null);
    }

    [UnityTest]
    public IEnumerator MiniProductionVector_CitySwitchFollowsTheSelectedCity()
    {
        var player = Game.Current.GetCurrentPlayer();
        player.Gold += 1000;
        var source = player.Capitol;
        var destination = ClaimSecondProductionCity(player);
        var choice = VectorableChoice(source, destination);
        var bystander = World.Current.GetCities().First(city => city != source && city != destination);
        var info = ModFactory.FindArmyInfo(source.Barracks.GetProductionKinds()[choice].ArmyInfoName);
        Assert.That(source.Barracks.StartProduction(info, destination), Is.True, "Fixture: vector the capital to the second city.");
        var overlay = MainMinimapOverlay();
        yield return null;

        yield return OpenProductionWithDevice(true);
        var picker = GameObject.FindGameObjectWithTag("CityProductionPanel").GetComponent<CityProduction>();
        Assert.That(picker.GetViewModel().SelectedCity.City, Is.SameAs(source));
        Assert.That(TurnsText(picker), Does.EndWith(" - Loc"));
        AssertRoutes(overlay, source, destination, bystander, 2, 1);

        yield return PressProductionControl(picker, "NextProductionCityButton");
        Assert.That(picker.GetViewModel().SelectedCity.City, Is.SameAs(destination));
        yield return null;
        Assert.That(TurnsText(picker), Does.Not.Contain("Loc"), "The second city has no outgoing vector.");
        AssertRoutes(overlay, source, destination, bystander, 0, 0);

        yield return PressProductionControl(picker, "PreviousProductionCityButton");
        Assert.That(picker.GetViewModel().SelectedCity.City, Is.SameAs(source));
        yield return null;
        Assert.That(TurnsText(picker), Does.EndWith(" - Loc"));
        AssertRoutes(overlay, source, destination, bystander, 2, 1);

        yield return PressProductionControl(picker, "ExitButton");
        yield return WaitFor(() => !picker.gameObject.activeSelf);
        Assert.That(overlay.RouteDirections, Is.Null);
        Assert.That(source.Barracks.ArmyInTraining.DestinationCity, Is.SameAs(destination), "Browsing never changes the vector.");
    }

    private static int VectorableChoice(City source, City destination)
    {
        var kinds = source.Barracks.GetProductionKinds();
        var choice = kinds.FindIndex(kind =>
        {
            var info = ModFactory.FindArmyInfo(kind.ArmyInfoName);
            return Barracks.CanVectorArmy(info) && source.Barracks.CanRouteProductionTo(info, destination);
        });
        Assert.That(choice, Is.InRange(0, 3), "Fixture: the capital needs a vectorable option for the second city.");
        return choice;
    }

    private static MinimapCityOverlay MainMinimapOverlay()
    {
        var minimap = UnityUtilities.GameObjectHardFind("Minimap");
        Assert.That(minimap, Is.Not.Null);
        var overlay = minimap.GetComponentInChildren<MinimapCityOverlay>(true);
        Assert.That(overlay, Is.Not.Null);
        return overlay;
    }

    private static string TurnsText(CityProduction picker)
        => picker.GetComponentsInChildren<Text>(true).First(text => text.name == "TurnsRemainingText").text;

    private static void AssertRoutes(MinimapCityOverlay overlay, City origin, City destination, City bystander,
        int originBits, int destinationBits)
    {
        Assert.That(overlay.RouteDirections, Is.Not.Null, "The open production panel owns the minimap route outlines.");
        Assert.That(overlay.RouteDirections(origin), Is.EqualTo(originBits), "Origin: yellow outline is bit 2.");
        Assert.That(overlay.RouteDirections(destination), Is.EqualTo(destinationBits), "Destination: white outline is bit 1.");
        Assert.That(overlay.RouteDirections(bystander), Is.Zero);
    }

    private void CaptureProductionPickerVisible(CityProduction picker, string name)
    {
        Canvas.ForceUpdateCanvases();
        CaptureUiCanvasRestoring(picker.GetComponentInParent<Canvas>().rootCanvas, name, Screen.width, Screen.height);
    }
}
