using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Assets.Scripts.Managers;
using Assets.Scripts.UI;
using Assets.Tests.PlayMode;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.TestTools;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;

public sealed partial class ArmyUiInputTests
{
    private Army captureSelectionArmy;
    private City captureSelectionCity;
    private CityProduction captureSelectionPicker;

    // This drives the existing native capture command route, not a fabricated token.
    private IEnumerator OpenCaptureSelectionModal(int remaining)
    {
        var player = Game.Current.GetCurrentPlayer();
        player.Gold = 10000;
        captureSelectionCity = Game.Current.Players[1].Capitol;
        var origin = World.Current.Map[captureSelectionCity.X - 1, captureSelectionCity.Y];
        foreach (var army in player.GetArmies()) army.MovesRemaining = 0;
        Assert.That(origin.GetAllArmies(), Is.Empty);
        foreach (var tile in captureSelectionCity.GetTiles()) Assert.That(tile.GetAllArmies(), Is.Empty);
        // A normal castle costs one, but attacks require at least two moves.
        // This derived terrain fixture reaches zero by actual capture spending.
        if (remaining == 0)
            foreach (var tile in captureSelectionCity.GetTiles()) tile.Terrain = MapBuilder.TerrainKinds["Forest"];
        captureSelectionArmy = player.ConscriptArmy(ArmyInfo.GetArmyInfo("Cavalry"), origin);
        var entryCost = captureSelectionArmy.GetEffectiveMovementCost(captureSelectionCity.Tile);
        if (remaining == 0) Assert.That(entryCost, Is.GreaterThanOrEqualTo(2));
        captureSelectionArmy.MovesRemaining = remaining + entryCost;
        Assert.That(captureSelectionCity.Tile.CanAttackHere(new List<Army> { captureSelectionArmy }), Is.True);
        manager.SelectArmies(new List<Army> { captureSelectionArmy });
        yield return new WaitForLastCommand(manager.ControllerProvider);
        yield return WaitForCapturePointer(captureSelectionArmy, captureSelectionCity);
        yield return Click(ScreenPoint(captureSelectionCity.Tile));
        Assert.That(input.LastPrimaryAction, Is.EqualTo("army.attack"));
        yield return new WaitForLastCommand(manager.ControllerProvider);
        Assert.That(captureSelectionCity.Player, Is.SameAs(player));
        Assert.That(captureSelectionArmy.Tile.City, Is.SameAs(captureSelectionCity));
        Assert.That(captureSelectionArmy.MovesRemaining, Is.EqualTo(remaining));
        var panel = GameObject.FindGameObjectWithTag("CityProductionPanel");
        Assert.That(panel, Is.Not.Null);
        captureSelectionPicker = panel.GetComponent<CityProduction>();
        Assert.That(captureSelectionPicker, Is.Not.Null);
    }

    private IEnumerator WaitForCapturePointer(Army army, City city)
    {
        // Direct fixture recruitment precedes the next native draw and camera-follow tick.
        var armies = unity.GetComponent<ArmyManager>();
        yield return WaitFor(() => armies.ArmyDictionary.ContainsKey(army.Id));
        var camera = GameObject.FindGameObjectWithTag("MainCamera").GetComponent<Camera>();
        var deadline = Time.realtimeSinceStartup + 2f;
        int stableFrames = 0;
        while (stableFrames < 3)
        {
            var previous = camera.transform.position;
            yield return null;
            stableFrames = (camera.transform.position - previous).sqrMagnitude < 0.000001f ? stableFrames + 1 : 0;
            Assert.That(Time.realtimeSinceStartup, Is.LessThan(deadline), "Native selection camera never settled.");
        }
        Canvas.ForceUpdateCanvases();
        Assert.That(input.CanAcceptGameplayInput, Is.True, () => SavePermitTestWait.Describe(unity));
        Assert.That(input.InputMode, Is.EqualTo(InputMode.Game));
        Assert.That(Game.Current.GameState, Is.EqualTo(GameState.SelectedArmy));
        Assert.That(Game.Current.GetSelectedArmies(), Is.EqualTo(new[] { army }));
        var hits = new List<RaycastResult>();
        EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current)
            { position = ScreenPoint(city.Tile) }, hits);
        Assert.That(hits.Any(hit => hit.module is UnityEngine.UI.GraphicRaycaster), Is.False,
            () => "Capture pointer is covered by: " + string.Join(",", hits.Select(hit => hit.gameObject.name)));
    }

    private void AssertCaptureSelectionRetained()
    {
        Assert.That(Game.Current.GetSelectedArmies(), Is.EqualTo(new[] { captureSelectionArmy }));
        Assert.That(captureSelectionArmy.Tile.VisitingArmies, Does.Contain(captureSelectionArmy));
        Assert.That(captureSelectionArmy.MovesRemaining, Is.EqualTo(7));
    }

    private void ChooseCaptureVectorOption()
    {
        var kinds = captureSelectionCity.Barracks.GetProductionKinds().ToArray();
        var index = System.Array.FindIndex(kinds, kind => Barracks.CanVectorArmy(ModFactory.FindArmyInfo(kind.ArmyInfoName)));
        Assert.That(index, Is.InRange(0, 3), "Fixture must offer a vectorable army.");
        var click = typeof(CityProduction).GetMethod("OnArmy" + (index + 1) + "Click");
        Assert.That(click, Is.Not.Null);
        click.Invoke(captureSelectionPicker, null);
        captureSelectionPicker.OnLocClick();
        Assert.That(unity.ProductionMode, Is.EqualTo(ProductionMode.SelectDestination));
        Assert.That(input.InputMode, Is.EqualTo(InputMode.Game));
    }

    [UnityTest]
    public IEnumerator CaptureSelection_VectorCancelAndExitKeepLiveStack()
    {
        yield return OpenCaptureSelectionModal(7);
        AssertCaptureSelectionRetained();
        ChooseCaptureVectorOption();
        yield return new WaitForLastCommand(manager.ControllerProvider);
        AssertCaptureSelectionRetained();
        captureSelectionPicker.CancelDestination();
        yield return new WaitForLastCommand(manager.ControllerProvider);
        Assert.That(unity.ProductionMode, Is.EqualTo(ProductionMode.CitySelected));
        Assert.That(input.InputMode, Is.EqualTo(InputMode.UI));
        AssertCaptureSelectionRetained();
        captureSelectionPicker.OnExitClick();
        yield return new WaitForLastCommand(manager.ControllerProvider);
        Assert.That(unity.ProductionMode, Is.EqualTo(ProductionMode.None));
        AssertCaptureSelectionRetained();
    }

    [UnityTest]
    public IEnumerator CaptureSelection_VectorCommitDoesNotMoveCapturedStack()
    {
        yield return OpenCaptureSelectionModal(7);
        AssertCaptureSelectionRetained();
        var tile = captureSelectionArmy.Tile;
        var destination = Game.Current.GetCurrentPlayer().Capitol;
        Assert.That(destination, Is.Not.SameAs(captureSelectionCity));
        ChooseCaptureVectorOption();
        var point = ScreenPoint(destination.Tile);
        var hits = new List<RaycastResult>();
        EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current) { position = point }, hits);
        Assert.That(hits.Any(hit => hit.module is UnityEngine.UI.GraphicRaycaster), Is.False,
            "The native destination click must reach the map, not a covering panel.");
        yield return Click(point);
        Assert.That(input.LastPrimaryAction, Is.EqualTo("production.select-destination"));
        yield return WaitFor(() => input.InputMode == InputMode.UI);
        yield return new WaitForLastCommand(manager.ControllerProvider);
        Assert.That(captureSelectionCity.Barracks.ArmyInTraining, Is.Not.Null);
        Assert.That(captureSelectionCity.Barracks.ArmyInTraining.DestinationCity, Is.SameAs(destination));
        Assert.That(captureSelectionArmy.Tile, Is.SameAs(tile));
        AssertCaptureSelectionRetained();
        captureSelectionPicker.OnExitClick();
        yield return new WaitForLastCommand(manager.ControllerProvider);
        AssertCaptureSelectionRetained();
    }

    [UnityTest]
    public IEnumerator CaptureSelection_ExhaustedCaptureKeepsExistingDeselection()
    {
        yield return OpenCaptureSelectionModal(0);
        Assert.That(Game.Current.ArmiesSelected(), Is.False);
        captureSelectionPicker.OnExitClick();
        yield return new WaitForLastCommand(manager.ControllerProvider);
        Assert.That(Game.Current.ArmiesSelected(), Is.False);
        Assert.That(captureSelectionArmy.MovesRemaining, Is.Zero);
    }

    [UnityTest]
    public IEnumerator CaptureSelection_LostMovesBeforeExitCannotPreserveOrRefill()
    {
        yield return OpenCaptureSelectionModal(7);
        captureSelectionArmy.MovesRemaining = 0;
        captureSelectionPicker.OnExitClick();
        yield return new WaitForLastCommand(manager.ControllerProvider);
        Assert.That(Game.Current.ArmiesSelected(), Is.False);
        Assert.That(captureSelectionArmy.MovesRemaining, Is.Zero);
    }

    [UnityTest]
    public IEnumerator CaptureSelection_ReplacedSelectionIsNotRestoredOnExit()
    {
        yield return OpenCaptureSelectionModal(7);
        Game.Current.DeselectArmies();
        hero.MovesRemaining = 3;
        Game.Current.SelectArmies(new List<Army> { hero });
        captureSelectionPicker.OnExitClick();
        yield return new WaitForLastCommand(manager.ControllerProvider);
        Assert.That(Game.Current.ArmiesSelected(), Is.False,
            "An invalid capture token falls back to existing production deselection; never reselect the old stack.");
        Assert.That(captureSelectionArmy.Tile.GetAllArmies(), Does.Contain(captureSelectionArmy));
        Assert.That(hero.MovesRemaining, Is.EqualTo(3));
    }

    [UnityTest]
    public IEnumerator CaptureSelection_GenericProductionStillDeselectsAfterCaptureModal()
    {
        yield return OpenCaptureSelectionModal(7);
        captureSelectionPicker.OnExitClick();
        yield return new WaitForLastCommand(manager.ControllerProvider);
        // Manual selection also makes this an independent negative control on the baseline.
        Game.Current.SelectArmies(new List<Army> { captureSelectionArmy });
        unity.SetProductionMode(ProductionMode.SelectCity);
        captureSelectionPicker.Initialize(unity, captureSelectionCity);
        captureSelectionPicker.gameObject.SetActive(true);
        yield return new WaitForLastCommand(manager.ControllerProvider);
        Assert.That(Game.Current.ArmiesSelected(), Is.False);
        ChooseCaptureVectorOption();
        yield return new WaitForLastCommand(manager.ControllerProvider);
        Assert.That(Game.Current.ArmiesSelected(), Is.False);
        captureSelectionPicker.CancelDestination();
        captureSelectionPicker.OnExitClick();
        yield return new WaitForLastCommand(manager.ControllerProvider);
        Assert.That(Game.Current.ArmiesSelected(), Is.False);
    }
}
