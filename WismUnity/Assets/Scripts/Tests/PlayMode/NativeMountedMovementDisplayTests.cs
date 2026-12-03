using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Assets.Scripts.UI;
using Assets.Scripts.Managers;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules.Infos;

// Uses its native TestWorld setup/teardown, bounded waits, real queue and LateUpdate.
public sealed partial class ArmyUiInputTests
{
    [UnityTest]
    public IEnumerator MountedDisplay_NativeFlightMoveAndReselectionShowRemainingCarrierBudget()
    {
        var originalTile = hero.Tile;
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

        // Spend the last point through the native queue; never refill after fixture setup.
        Assert.That(carrier.CanFly, Is.True);
        Assert.That(target.IsNeighbor(originalTile), Is.True);
        Assert.That(originalTile.CanTraverseHere(stack), Is.True);
        Assert.That(carrier.GetEffectiveMovementCost(originalTile), Is.EqualTo(1));
        var commands = manager.ControllerProvider.CommandController;
        var beforeReturnId = commands.GetLastCommand().Id;
        manager.MoveSelectedArmies(originalTile.X, originalTile.Y);
        var returnMove = commands.GetLastCommand() as Wism.Client.Commands.Armies.MoveOnceCommand;
        Assert.That(returnMove, Is.Not.Null);
        Assert.That(returnMove.Id, Is.GreaterThan(beforeReturnId));
        Assert.That(returnMove.X, Is.EqualTo(originalTile.X));
        Assert.That(returnMove.Y, Is.EqualTo(originalTile.Y));
        Assert.That(returnMove.Armies, Is.EquivalentTo(stack));
        yield return MountedDisplayCommandSucceeded();
        Assert.That(returnMove.Result, Is.EqualTo(Wism.Client.Controllers.ActionState.Succeeded));
        Assert.That(hero.Tile, Is.SameAs(originalTile));
        Assert.That(carrier.Tile, Is.SameAs(originalTile));
        Assert.That(hero.MovesRemaining, Is.Zero);
        Assert.That(carrier.MovesRemaining, Is.Zero);

        manager.SelectArmies(stack);
        yield return MountedDisplayCommandSucceeded();
        Assert.That(Game.Current.GetSelectedArmies(), Is.EquivalentTo(stack));
        Assert.That(hero.MovesRemaining, Is.Zero);
        Assert.That(carrier.MovesRemaining, Is.Zero);
        yield return MountedDisplayShows("0");

        Assert.That(originalTile.IsNeighbor(target), Is.True);
        Assert.That(target.Terrain.ShortName, Is.EqualTo("Grass"));
        Assert.That(target.HasCity() || target.HasLocation(), Is.False);
        Assert.That(target.GetAllArmies(), Is.Empty);
        Assert.That(target.CanTraverseHere(stack), Is.True, "The remaining rejection must not be illegal terrain.");
        var beforeRejectedId = commands.GetLastCommand().Id;
        manager.MoveSelectedArmies(target.X, target.Y);
        var rejectedMove = commands.GetLastCommand() as Wism.Client.Commands.Armies.MoveOnceCommand;
        Assert.That(rejectedMove, Is.Not.Null);
        Assert.That(rejectedMove.Id, Is.GreaterThan(beforeRejectedId));
        Assert.That(rejectedMove.X, Is.EqualTo(target.X));
        Assert.That(rejectedMove.Y, Is.EqualTo(target.Y));
        Assert.That(rejectedMove.Armies, Is.EquivalentTo(stack));
        yield return WaitFor(() => rejectedMove.Result != Wism.Client.Controllers.ActionState.NotStarted &&
                                  rejectedMove.Result != Wism.Client.Controllers.ActionState.InProgress);
        Assert.That(rejectedMove.Result, Is.EqualTo(Wism.Client.Controllers.ActionState.Failed));
        yield return WaitFor(() => unity.LastCommandId == rejectedMove.Id &&
            commands.GetLastCommand().Id == rejectedMove.Id && input.InputMode == InputMode.Game &&
            input.CanAcceptGameplayInput && unity.ExecutionMode == Assets.Scripts.Managers.ExecutionMode.Running);
        Assert.That(hero.Tile, Is.SameAs(originalTile));
        Assert.That(carrier.Tile, Is.SameAs(originalTile));
        Assert.That(target.GetAllArmies(), Is.Empty);
        Assert.That(hero.MovesRemaining, Is.Zero);
        Assert.That(carrier.MovesRemaining, Is.Zero);
        Assert.That(Game.Current.ArmiesSelected(), Is.False, "Exhausted native move deselects through QuitSelectedArmies.");
        manager.SelectArmies(stack);
        var reselect = commands.GetLastCommand();
        Assert.That(reselect.Id, Is.GreaterThan(rejectedMove.Id));
        yield return MountedDisplayCommandSucceeded();
        yield return WaitFor(() => unity.LastCommandId == reselect.Id &&
            commands.GetLastCommand().Id == reselect.Id && input.InputMode == InputMode.Game &&
            input.CanAcceptGameplayInput && unity.ExecutionMode == Assets.Scripts.Managers.ExecutionMode.Running);
        Assert.That(Game.Current.GetSelectedArmies(), Is.EquivalentTo(stack));
        Assert.That(hero.MovesRemaining, Is.Zero);
        Assert.That(carrier.MovesRemaining, Is.Zero);
        yield return MountedDisplayShows("0");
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
