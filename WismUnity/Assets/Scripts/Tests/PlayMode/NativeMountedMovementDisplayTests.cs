using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Assets.Scripts.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules.Infos;

// Private uncompiled/unrun draft. Add to the existing ArmyUiInputTests partial fixture.
// Uses its native TestWorld setup/teardown, bounded waits, real queue and LateUpdate.
public sealed partial class ArmyUiInputTests
{
    [UnityTest]
    public IEnumerator MountedDisplay_NativeFlightMoveAndReselectionShowRemainingCarrierBudget()
    {
        var carrier = Game.Current.GetCurrentPlayer().ConscriptArmy(ArmyInfo.GetArmyInfo("Griffins"), hero.Tile);
        Assert.That(carrier.Tile, Is.SameAs(hero.Tile));
        hero.MovesRemaining = 0;
        carrier.MovesRemaining = 2;
        var stack = new List<Army> { hero, carrier };
        manager.SelectArmies(stack);
        yield return MountedDisplayCommandSucceeded();
        Assert.That(Game.Current.GetSelectedArmies(), Is.EquivalentTo(stack));
        yield return MountedDisplayShows("2");

        var target = hero.Tile.GetNineGrid().Cast<Tile>().FirstOrDefault(tile =>
            tile != null && hero.Tile.IsNeighbor(tile) && !tile.HasCity() && !tile.HasLocation() &&
            tile.Terrain.ShortName == "Grass" && tile.GetAllArmies().Count == 0);
        Assert.That(target, Is.Not.Null, "Fixture needs an adjacent empty grass destination.");
        manager.MoveSelectedArmies(target.X, target.Y);
        yield return MountedDisplayCommandSucceeded();
        Assert.That(hero.Tile, Is.SameAs(target));
        Assert.That(carrier.Tile, Is.SameAs(target));
        Assert.That(hero.MovesRemaining, Is.Zero);
        Assert.That(carrier.MovesRemaining, Is.EqualTo(1));

        // Current arrival logic may deselect a zero-move rider; reselect without refilling.
        manager.SelectArmies(stack);
        yield return MountedDisplayCommandSucceeded();
        yield return MountedDisplayShows("1");
        manager.SelectArmies(new List<Army> { hero });
        yield return MountedDisplayCommandSucceeded();
        yield return MountedDisplayShows("0");
        manager.SelectArmies(stack);
        yield return MountedDisplayCommandSucceeded();
        yield return MountedDisplayShows("1");
        Assert.That(carrier.MovesRemaining, Is.EqualTo(1));
        Assert.That(hero.MovesRemaining, Is.Zero);
    }

    [UnityTest]
    public IEnumerator MountedDisplay_NativeOrdinaryMemberKeepsStackMinimum()
    {
        var player = Game.Current.GetCurrentPlayer();
        var carrier = player.ConscriptArmy(ArmyInfo.GetArmyInfo("Griffins"), hero.Tile);
        var infantry = player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), hero.Tile);
        Assert.That(carrier.Tile, Is.SameAs(hero.Tile));
        Assert.That(infantry.Tile, Is.SameAs(hero.Tile));
        hero.MovesRemaining = 0;
        carrier.MovesRemaining = 5;
        infantry.MovesRemaining = 3;
        manager.SelectArmies(new List<Army> { hero, carrier, infantry });
        yield return MountedDisplayCommandSucceeded();
        Assert.That(Game.Current.GetSelectedArmies(), Is.EquivalentTo(new[] { hero, carrier, infantry }));
        yield return MountedDisplayShows("0");
        manager.SelectArmies(new List<Army> { carrier });
        yield return MountedDisplayCommandSucceeded();
        yield return MountedDisplayShows("5");
        Assert.That(hero.MovesRemaining, Is.Zero);
        Assert.That(infantry.MovesRemaining, Is.EqualTo(3));
    }

    [UnityTest]
    public IEnumerator MountedDisplay_NativeWaterTransportShowsNavyBudget()
    {
        var player = Game.Current.GetCurrentPlayer();
        var water = World.Current.Map.Cast<Tile>().FirstOrDefault(tile =>
            tile != null && tile.Terrain.ShortName == "Water" && !tile.HasCity() &&
            !tile.HasLocation() && tile.GetAllArmies().Count == 0);
        Assert.That(water, Is.Not.Null, "Fixture needs an empty water tile.");
        var navy = player.ConscriptArmy(ArmyInfo.GetArmyInfo("Navy"), water);
        var infantry = player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), hero.Tile);
        Assert.That(navy.Tile, Is.SameAs(water));
        // Explicit fixture staging; not an embark-action proof.
        infantry.Tile.RemoveArmies(new List<Army> { infantry });
        water.AddArmies(new List<Army> { infantry }, false);
        navy.MovesRemaining = 6;
        infantry.MovesRemaining = 0;
        manager.SelectArmies(new List<Army> { infantry, navy });
        yield return MountedDisplayCommandSucceeded();
        Assert.That(Game.Current.GetSelectedArmies(), Is.EquivalentTo(new[] { infantry, navy }));
        yield return MountedDisplayShows("6");
        Assert.That(navy.MovesRemaining, Is.EqualTo(6));
        Assert.That(infantry.MovesRemaining, Is.Zero);
        Assert.That(water.GetAllArmies(), Is.EquivalentTo(new[] { infantry, navy }));
    }

    private IEnumerator MountedDisplayCommandSucceeded()
    {
        var command = manager.ControllerProvider.CommandController.GetLastCommand();
        Assert.That(command, Is.Not.Null);
        yield return WaitFor(() => command.Result != Wism.Client.Controllers.ActionState.NotStarted &&
                                  command.Result != Wism.Client.Controllers.ActionState.InProgress);
        Assert.That(command.Result, Is.EqualTo(Wism.Client.Controllers.ActionState.Succeeded), command.ToString());
    }

    private IEnumerator MountedDisplayShows(string expected)
    {
        var panel = Object.FindFirstObjectByType<InformationUpdate>(FindObjectsInactive.Include);
        Assert.That(panel, Is.Not.Null);
        Assert.That(panel.isActiveAndEnabled, Is.True);
        var label = panel.transform.Find("Label2").GetComponent<Text>();
        var value = panel.transform.Find("Value2").GetComponent<Text>();
        yield return WaitFor(() => label.text == "Move:" && value.text == expected);
        var before = State();
        for (var frame = 0; frame < 3; frame++)
        {
            yield return null;
            Assert.That(label.text, Is.EqualTo("Move:"));
            Assert.That(value.text, Is.EqualTo(expected), "Inspect real LateUpdate output, not direct mapping invocation.");
            Assert.That(UnityUtilities.GameObjectHardFind("InformationPanel").GetComponent<CanvasGroup>().alpha,
                Is.EqualTo(1f), "The correct field must also be visible.");
            Assert.That(State(), Is.EqualTo(before), "Display frames must not issue game commands or spend moves.");
        }
    }
}
