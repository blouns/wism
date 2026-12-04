using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Assets.Scripts.UI;
using Assets.Tests.PlayMode;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules.Infos;

public sealed partial class ArmyUiInputTests
{
    [UnityTest]
    public IEnumerator NextArmy_StaleTileSingleInputFindsMovedCavalry()
    {
        var player = Game.Current.GetCurrentPlayer();
        foreach (var army in player.GetArmies()) army.MovesRemaining = 0;
        var origin = World.Current.Map[2, 2];
        var destination = World.Current.Map[3, 2];
        Assert.That(origin.GetAllArmies(), Is.Empty);
        Assert.That(destination.GetAllArmies(), Is.Empty);
        var cavalry = player.ConscriptArmy(ArmyInfo.GetArmyInfo("Cavalry"), origin);
        var field = typeof(Game).GetField("nextArmyQueue", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(field, Is.Not.Null);
        field.SetValue(Game.Current, new List<Tile> { origin });
        origin.RemoveArmies(new List<Army> { cavalry });
        destination.AddArmies(new List<Army> { cavalry });
        cavalry.MovesRemaining = 7;

        // Real input command/processor, exactly once. No second-call recovery.
        manager.SelectNextArmy();
        yield return new WaitForLastCommand(manager.ControllerProvider);
        yield return null;
        Assert.That(Game.Current.GetSelectedArmies(), Is.EqualTo(new[] { cavalry }));
        Assert.That(cavalry.MovesRemaining, Is.EqualTo(7));
        Assert.That(cavalry.Tile, Is.SameAs(destination));
    }

    [UnityTest]
    public IEnumerator CaptureSelection_MobileCavalrySurvivesProductionModalWithoutNextInput()
    {
        var player = Game.Current.GetCurrentPlayer();
        var enemy = Game.Current.Players[1];
        var city = enemy.Capitol;
        var origin = World.Current.Map[city.X - 1, city.Y];
        foreach (var army in player.GetArmies()) army.MovesRemaining = 0;
        Assert.That(origin.GetAllArmies(), Is.Empty);
        foreach (var tile in city.GetTiles()) Assert.That(tile.GetAllArmies(), Is.Empty);
        var cavalry = player.ConscriptArmy(ArmyInfo.GetArmyInfo("Cavalry"), origin);
        cavalry.MovesRemaining = 12;
        manager.SelectArmies(new List<Army> { cavalry });
        yield return new WaitForLastCommand(manager.ControllerProvider);
        yield return WaitForCapturePointer(cavalry, city);
        yield return Click(ScreenPoint(city.Tile));
        Assert.That(input.LastPrimaryAction, Is.EqualTo("army.attack"));
        yield return new WaitForLastCommand(manager.ControllerProvider);
        Assert.That(city.Player, Is.SameAs(player));
        Assert.That(cavalry.Tile.City, Is.SameAs(city));
        Assert.That(cavalry.MovesRemaining, Is.GreaterThan(0));

        var panelObject = GameObject.FindGameObjectWithTag("CityProductionPanel");
        Assert.That(panelObject, Is.Not.Null, "Native capture must actually open production.");
        var picker = panelObject.GetComponent<CityProduction>();
        Assert.That(picker, Is.Not.Null);
        picker.OnExitClick();
        yield return new WaitForLastCommand(manager.ControllerProvider);
        yield return null;
        Assert.That(Game.Current.GetSelectedArmies(), Is.EqualTo(new[] { cavalry }),
            "Independent capture-selection contract: do not press Next to mask deselection.");
    }
}
