using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Assets.Scripts.UI;
using Assets.Tests.PlayMode;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Wism.Client.Core;
using Wism.Client.Core.Armies;
using Wism.Client.MapObjects;
using Wism.Client.Modules;

// Production report live-state corrections: city loss AFTER the report opens (stale cache),
// and paid deliveries returning home counted once as arriving. Found by name; compiles on base.
public sealed partial class ArmyUiInputTests
{
    [UnityTest]
    public IEnumerator ProductionReport_DestinationLostAfterOpenIsNotNavigable()
    {
        var player = Game.Current.GetCurrentPlayer();
        player.Gold += 1000;
        var source = player.Capitol;
        var destination = ClaimSecondProductionCity(player);
        var info = ModFactory.FindArmyInfo(source.Barracks.GetProductionKinds()[VectorableChoice(source, destination)].ArmyInfoName);
        Assert.That(source.Barracks.StartProduction(info, destination), Is.True);
        var enemy = Game.Current.Players.First(other => other != player);
        yield return null;

        yield return OpenProductionWithDevice(true);
        var picker = GameObject.FindGameObjectWithTag("CityProductionPanel").GetComponent<CityProduction>();
        var arrow = ReportButton(picker, "DestinationProductionCityButton");
        Assert.That(arrow.interactable, Is.True, "Fixture: the arrow is enabled while the destination is owned.");
        Assert.That(picker.GetViewModel().Cities.Select(city => city.City), Has.Member(destination));

        // Lose the destination while the report is open; act in the same frame on the stale cache.
        enemy.ClaimCity(destination);
        Assert.That(destination.Player, Is.SameAs(enemy), "Fixture: the capture took effect after the report opened.");
        arrow.onClick.Invoke();
        Assert.That(picker.GetViewModel().SelectedCity.City, Is.SameAs(source), "A stale arrow cannot open a lost city.");
        Assert.That(picker.GetViewModel().Cities.Select(city => city.City), Has.No.Member(destination),
            "The stale report is rebuilt from live ownership.");

        yield return null;
        yield return Click(ProductionMinimapPoint(destination));
        yield return null;
        Assert.That(picker.gameObject.activeSelf, Is.True);
        Assert.That(picker.GetViewModel().SelectedCity.City, Is.SameAs(source), "A minimap click on the lost city is ignored.");
        var stale = picker.GetComponentsInChildren<Button>(true).Where(button => button.name.StartsWith("DestinationProductionCityButton"));
        Assert.That(stale.All(button => !button.interactable || button.GetComponentInChildren<Text>().text != "To " + destination.DisplayName),
            Is.True, "No enabled arrow leads to the lost city.");
        yield return PressProductionControl(picker, "ExitButton");
        yield return WaitFor(() => !picker.gameObject.activeSelf);
    }

    [UnityTest]
    public IEnumerator ProductionReport_OriginLostAfterOpenMovesToALiveCity()
    {
        var player = Game.Current.GetCurrentPlayer();
        player.Gold += 1000;
        var source = player.Capitol;
        var destination = ClaimSecondProductionCity(player);
        var info = ModFactory.FindArmyInfo(source.Barracks.GetProductionKinds()[VectorableChoice(source, destination)].ArmyInfoName);
        Assert.That(source.Barracks.StartProduction(info, destination), Is.True);
        var enemy = Game.Current.Players.First(other => other != player);
        yield return MoveHeroOutOfCities();
        Assert.That(source.GetTiles().All(tile => !tile.HasAnyArmies()), Is.True, "Fixture: the origin is empty so it can be captured.");

        yield return OpenProductionWithDevice(true);
        var picker = GameObject.FindGameObjectWithTag("CityProductionPanel").GetComponent<CityProduction>();
        yield return PressProductionControl(picker, "DestinationProductionCityButton");
        Assert.That(picker.GetViewModel().SelectedCity.City, Is.SameAs(destination));
        var incoming = ReportButton(picker, "SourceProductionCityButton1");
        Assert.That(incoming.interactable, Is.True);

        // Lose the origin while the report shows the destination; use the stale incoming arrow.
        enemy.ClaimCity(source);
        Assert.That(source.Player, Is.SameAs(enemy), "Fixture: the capture took effect after the report opened.");
        incoming.onClick.Invoke();
        Assert.That(picker.GetViewModel().SelectedCity.City, Is.SameAs(destination), "A stale arrow cannot open a lost origin.");
        Assert.That(picker.GetViewModel().Cities.Select(city => city.City), Has.No.Member(source));

        yield return Click(ProductionMinimapPoint(source));
        yield return null;
        Assert.That(picker.GetViewModel().SelectedCity.City, Is.SameAs(destination), "A minimap click on the lost origin is ignored.");
        yield return PressProductionControl(picker, "ExitButton");
        yield return WaitFor(() => !picker.gameObject.activeSelf);
    }

    [UnityTest]
    public IEnumerator ProductionReport_SelectedCityLostAfterOpenRebuildsOnLiveCity()
    {
        var player = Game.Current.GetCurrentPlayer();
        var source = player.Capitol;
        var destination = ClaimSecondProductionCity(player);
        var enemy = Game.Current.Players.First(other => other != player);
        yield return MoveHeroOutOfCities();
        Assert.That(source.GetTiles().All(tile => !tile.HasAnyArmies()), Is.True, "Fixture: the capital is empty so it can be captured.");

        yield return OpenProductionWithDevice(true);
        var picker = GameObject.FindGameObjectWithTag("CityProductionPanel").GetComponent<CityProduction>();
        Assert.That(picker.GetViewModel().SelectedCity.City, Is.SameAs(source));
        enemy.ClaimCity(source);
        Assert.That(source.Player, Is.SameAs(enemy), "Fixture: the capture took effect after the report opened.");
        yield return null;
        yield return null;
        Assert.That(picker.gameObject.activeSelf, Is.True);
        Assert.That(picker.GetViewModel().Cities.Select(city => city.City), Is.EqualTo(new[] { destination }));
        Assert.That(picker.GetViewModel().SelectedCity.City, Is.SameAs(destination), "The report moves to the remaining live city.");
        yield return PressProductionControl(picker, "ExitButton");
        yield return WaitFor(() => !picker.gameObject.activeSelf);
    }

    // The accepted starting hero stands in the capital; a city with armies cannot be claimed.
    // Park it on the nearest open grass tile outside every city footprint before opening.
    private IEnumerator MoveHeroOutOfCities()
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        var site = World.Current.Map.Cast<Tile>().Where(tile => tile.Terrain.ShortName == "Grass" &&
                !tile.HasAnyArmies() && tile.City == null && tile.Location == null)
            .OrderBy(tile => Mathf.Abs(tile.X - hero.X) + Mathf.Abs(tile.Y - hero.Y)).First();
        hero.Tile.RemoveArmies(new List<Army> { hero });
        site.AddArmy(hero);
        Assert.That(hero.Tile, Is.SameAs(site));
        Assert.That(hero.Tile.City, Is.Null);
        yield return null;
    }

    [UnityTest]
    public IEnumerator ProductionReport_ReturningDeliveriesCountOnceAsArriving()
    {
        var player = Game.Current.GetCurrentPlayer();
        var source = player.Capitol;
        var destination = ClaimSecondProductionCity(player);
        var info = ModFactory.FindArmyInfo(source.Barracks.GetProductionKinds()[0].ArmyInfoName);
        source.Barracks.StopProduction();
        // Two paid deliveries rerouted home (destination cleared), one still travelling and
        // one waiting, plus one ordinary delivery to the second city.
        source.Barracks.ArmiesToDeliver = new Queue<ArmyInTraining>(new[]
        {
            new ArmyInTraining { ArmyInfo = info, DisplayName = info.DisplayName, ProductionCity = source, DestinationCity = null, TurnsToDeliver = 1 },
            new ArmyInTraining { ArmyInfo = info, DisplayName = info.DisplayName, ProductionCity = source, DestinationCity = null, TurnsToDeliver = 0 },
            new ArmyInTraining { ArmyInfo = info, DisplayName = info.DisplayName, ProductionCity = source, DestinationCity = destination, TurnsToDeliver = 2 }
        });
        var before = TerminalState();
        yield return null;

        yield return OpenProductionWithDevice(true);
        var picker = GameObject.FindGameObjectWithTag("CityProductionPanel").GetComponent<CityProduction>();
        Assert.That(picker.GetViewModel().SelectedCity.City, Is.SameAs(source));
        Assert.That(ReportText(picker, "ProductionCityText"), Does.EndWith(": Idle"), "Training stays excluded.");
        Assert.That(ReportText(picker, "ProductionTransitText"),
            Is.EqualTo($"In transit: {info.DisplayName} x2 arriving / {info.DisplayName} departing"),
            "Both returning deliveries, including the waiting one, arrive home exactly once.");

        yield return PressProductionControl(picker, "NextProductionCityButton");
        Assert.That(picker.GetViewModel().SelectedCity.City, Is.SameAs(destination));
        Assert.That(ReportText(picker, "ProductionTransitText"),
            Is.EqualTo($"In transit: {info.DisplayName} arriving / none departing"),
            "Only the one delivery bound here arrives; returning units are not counted twice.");
        Assert.That(source.Barracks.ArmiesToDeliver.Count, Is.EqualTo(3));
        Assert.That(TerminalState(), Is.EqualTo(before));
        yield return PressProductionControl(picker, "ExitButton");
        yield return WaitFor(() => !picker.gameObject.activeSelf);
    }
}
