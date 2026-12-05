using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Assets.Tests.PlayMode;
using NUnit.Framework;
using UnityEngine.TestTools;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.Data.Entities;
using Wism.Client.Factories;
using Wism.Client.MapObjects;
using Wism.Client.Modules;

public sealed partial class ArmyUiInputTests
{
    [UnityTest]
    public IEnumerator MountedRange_NineQueuedStepsDebitCarrierAndStopAfterSplitRegroup()
    {
        var player = Game.Current.GetCurrentPlayer();
        var origin = World.Current.Map[2, 2];
        var hill = World.Current.Map[2, 3];
        var forest = World.Current.Map[3, 2];
        foreach (var tile in new[] { origin, hill, forest })
        {
            Assert.That(tile.GetAllArmies(), Is.Empty);
            Assert.That(tile.HasCity() || tile.HasLocation(), Is.False);
        }
        // Fixture staging only; all budget expenditure below goes through queued native moves.
        hero.Tile.RemoveArmies(new List<Army> { hero });
        origin.AddArmies(new List<Army> { hero });
        origin.Terrain = MapBuilder.TerrainKinds["Grass"];
        hill.Terrain = MapBuilder.TerrainKinds["Hill"];
        forest.Terrain = MapBuilder.TerrainKinds["Forest"];
        // Public production-override path: the same entity -> ArmyInTraining -> ConscriptArmy
        // route used when loading a city's barracks queue. ProductionCity is not read by conscription.
        var productionCity = World.Current.GetCities().FirstOrDefault();
        Assert.That(productionCity, Is.Not.Null);
        var production = ArmyInTrainingFactory.Load(new ArmyInTrainingEntity
        {
            ArmyShortName = "Griffins", ProductionCityShortName = productionCity.ShortName,
            Moves = 18, Strength = 6, Upkeep = 16, DisplayName = "Finite range carrier"
        }, World.Current);
        Assert.That(production.ArmyInfo, Is.Not.Null);
        Assert.That(production.ArmyInfo.ShortName, Is.EqualTo("Griffins"));
        Assert.That(production.Moves, Is.EqualTo(18));
        Assert.That(production.Strength, Is.EqualTo(6));
        var carrier = player.ConscriptArmy(production, origin);
        Assert.That(carrier.Tile, Is.SameAs(origin));
        Assert.That(carrier.Moves, Is.EqualTo(18));
        Assert.That(carrier.Strength, Is.EqualTo(6));
        Assert.That(carrier.MovesRemaining, Is.EqualTo(18));
        var stack = new List<Army> { hero, carrier };
        var route = new[] { hill, forest, origin };
        var expectedRider = hero.MovesRemaining;
        manager.SelectArmies(stack);
        yield return new WaitForLastCommand(manager.ControllerProvider);

        for (var step = 0; step < 9; step++)
        {
            if (step == 3 || step == 6)
            {
                manager.SelectArmies(new List<Army> { hero });
                yield return new WaitForLastCommand(manager.ControllerProvider);
                manager.SelectArmies(new List<Army> { carrier });
                yield return new WaitForLastCommand(manager.ControllerProvider);
                Assert.That(carrier.MovesRemaining, Is.EqualTo(18 - step * 2));
                Assert.That(hero.MovesRemaining, Is.EqualTo(expectedRider));
                manager.SelectArmies(stack);
                yield return new WaitForLastCommand(manager.ControllerProvider);
            }
            var target = route[step % route.Length];
            Assert.That(carrier.Tile.IsNeighbor(target), Is.True);
            Assert.That(Game.Current.MovementCoordinator.GetMovementCost(stack, carrier, target), Is.EqualTo(2));
            Assert.That(Game.Current.MovementCoordinator.GetArmiesWithApplicableMoves(stack, target),
                Is.EqualTo(new[] { carrier }));
            expectedRider = Math.Max(0, expectedRider - hero.GetEffectiveMovementCost(target));
            manager.MoveSelectedArmies(target.X, target.Y);
            var move = manager.ControllerProvider.CommandController.GetLastCommand();
            yield return new WaitForLastCommand(manager.ControllerProvider);
            Assert.That(move.Result, Is.EqualTo(ActionState.Succeeded), $"Step {step + 1}");
            Assert.That(carrier.Tile, Is.SameAs(target));
            Assert.That(hero.Tile, Is.SameAs(target));
            Assert.That(carrier.MovesRemaining, Is.EqualTo(16 - step * 2), $"Step {step + 1}");
            Assert.That(hero.MovesRemaining, Is.EqualTo(expectedRider), $"Step {step + 1}");
            if (step < 8)
            {
                Assert.That(Game.Current.GetSelectedArmies(), Is.EquivalentTo(stack));
                yield return MountedDisplayShows((16 - step * 2).ToString());
            }
        }

        var stoppedAt = carrier.Tile;
        manager.SelectArmies(stack);
        yield return new WaitForLastCommand(manager.ControllerProvider);
        manager.MoveSelectedArmies(hill.X, hill.Y);
        var rejected = manager.ControllerProvider.CommandController.GetLastCommand();
        yield return new WaitForLastCommand(manager.ControllerProvider);
        Assert.That(rejected.Result, Is.EqualTo(ActionState.Failed));
        Assert.That(hero.Tile, Is.SameAs(stoppedAt));
        Assert.That(carrier.Tile, Is.SameAs(stoppedAt));
        Assert.That(carrier.MovesRemaining, Is.Zero);
        Assert.That(hero.MovesRemaining, Is.EqualTo(expectedRider));
        var completedId = rejected.Id;
        for (var frame = 0; frame < 5; frame++) yield return null;
        Assert.That(manager.ControllerProvider.CommandController.GetLastCommand().Id, Is.EqualTo(completedId));
        Assert.That(unity.LastCommandId, Is.EqualTo(completedId));
    }
}
