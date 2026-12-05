using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Assets.Scripts.Managers;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Wism.Client.Commands;
using Wism.Client.Commands.Armies;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;

// Constructed native TestWorld journey, not a replay of a retained human save.
public sealed partial class ArmyUiInputTests
{
    [UnityTest]
    public IEnumerator ShoreDisembarkation_DepartedNavyLeavesPassengerAbleToLandButNotCrossWater()
    {
        yield return ShoreJourneyReady();
        if (Game.Current.ArmiesSelected())
        {
            manager.DeselectArmies();
            yield return ShoreJourneyTerminal(manager.ControllerProvider.CommandController.GetLastCommand(), ActionState.Succeeded);
        }

        var map = World.Current.Map;
        bool Empty(Tile t) => t != null && !t.HasCity() && !t.HasLocation() && t.GetAllArmies().Count == 0;
        var stranded = map.Cast<Tile>().OrderBy(t => t.Y).ThenBy(t => t.X).FirstOrDefault(t =>
            t.X > 2 && t.Y > 2 && t.X < map.GetLength(0) - 3 && t.Y < map.GetLength(1) - 3 &&
            Empty(t) && Empty(map[t.X - 1, t.Y]) && Empty(map[t.X + 1, t.Y]) &&
            Empty(map[t.X, t.Y - 1]) && Empty(map[t.X, t.Y + 1]));
        Assert.That(stranded, Is.Not.Null, "Constructed route needs five empty non-site/non-city tiles.");
        var dock = map[stranded.X - 1, stranded.Y];
        var navyDestination = map[stranded.X + 1, stranded.Y];
        var land = map[stranded.X, stranded.Y - 1];
        var openWater = map[stranded.X, stranded.Y + 1];
        foreach (var t in new[] { dock, stranded, navyDestination, openWater })
            t.Terrain = MapBuilder.TerrainKinds["Water"];
        land.Terrain = MapBuilder.TerrainKinds["Road"];
        Assert.That(land.Terrain.CanTraverse(true, false, false), Is.True);
        Assert.That(openWater.Terrain.CanTraverse(true, false, false), Is.False);
        Assert.That(stranded.IsNeighbor(land) && stranded.IsNeighbor(openWater), Is.True);

        var player = Game.Current.GetCurrentPlayer();
        Assert.That(player.IsHuman, Is.True);
        var navy = player.ConscriptArmy(ArmyInfo.GetArmyInfo("Navy"), dock);
        var passenger = player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), land);
        Assert.That(navy.Tile, Is.SameAs(dock));
        Assert.That(passenger.Tile, Is.SameAs(land));
        Assert.That(passenger.CanWalk && !passenger.CanFloat && !passenger.CanFly, Is.True);
        Assert.That(navy.CanFloat && !navy.CanWalk, Is.True);
        // Initial boarding is fixture staging only. Every subsequent move uses the native queue.
        passenger.Tile.RemoveArmies(new List<Army> { passenger });
        dock.AddArmies(new List<Army> { passenger }, false);
        Assert.That(dock.GetAllArmies(), Is.EquivalentTo(new[] { navy, passenger }));
        var renderer = unity.GetComponent<ArmyManager>();
        Assert.That(renderer, Is.Not.Null);
        yield return WaitFor(() => renderer.ArmyDictionary.ContainsKey(navy.Id) &&
                                  renderer.ArmyDictionary.ContainsKey(passenger.Id), State);

        var provider = manager.ControllerProvider;
        var initial = ShoreJourneySnapshot();
        var random = initial["Random"].DeepClone();
        var locations = initial["World"]["Locations"].DeepClone();
        int passengerMoves = passenger.MovesRemaining;
        int navyMoves = navy.MovesRemaining;
        int sailCost = navy.GetEffectiveMovementCost(stranded);
        int passengerSailCost = passenger.GetEffectiveMovementCost(stranded);
        int departureCost = navy.GetEffectiveMovementCost(navyDestination);
        int landCost = passenger.GetEffectiveMovementCost(land);
        Assert.That(landCost, Is.GreaterThan(0));
        Assert.That(passengerSailCost, Is.GreaterThan(0));
        Assert.That(passengerMoves, Is.GreaterThan(passengerSailCost + landCost));
        Assert.That(navyMoves, Is.GreaterThan(sailCost + departureCost));

        yield return ShoreJourneySelect(navy, passenger);
        yield return ShoreJourneyMove(stranded, ActionState.Succeeded, navy, passenger);
        Assert.That(navy.Tile, Is.SameAs(stranded));
        Assert.That(passenger.Tile, Is.SameAs(stranded));
        Assert.That(navy.MovesRemaining, Is.EqualTo(navyMoves - sailCost));
        Assert.That(passenger.MovesRemaining, Is.EqualTo(passengerMoves - passengerSailCost),
            "Naval affordability does not waive the passenger's actual movement debit.");

        yield return ShoreJourneySelect(navy);
        yield return ShoreJourneyMove(navyDestination, ActionState.Succeeded, navy);
        Assert.That(navy.Tile, Is.SameAs(navyDestination));
        Assert.That(stranded.GetAllArmies(), Is.EqualTo(new[] { passenger }), "The source must have NO navy now.");
        Assert.That(passenger.Tile, Is.SameAs(stranded));
        Assert.That(passenger.MovesRemaining, Is.EqualTo(passengerMoves - passengerSailCost));
        Assert.That(navy.MovesRemaining, Is.EqualTo(navyMoves - sailCost - departureCost));

        yield return ShoreJourneySelect(passenger);
        Assert.That(stranded.Armies == null || !stranded.Armies.Any(a => a.CanFloat), Is.True);
        Assert.That(stranded.VisitingArmies, Is.EqualTo(new[] { passenger }));
        Assert.That(openWater.GetAllArmies(), Is.Empty);
        var beforeRejected = ShoreJourneySnapshot();
        yield return ShoreJourneyMove(openWater, ActionState.Failed, passenger);
        Assert.That(JToken.DeepEquals(beforeRejected, ShoreJourneySnapshot()), Is.True,
            "Origin admission must not permit empty open water or charge a rejected move.");
        Assert.That(passenger.Tile, Is.SameAs(stranded));
        Assert.That(openWater.GetAllArmies(), Is.Empty);

        // A real later selection proves the rejected native command did not strand the queue/input.
        yield return ShoreJourneySelect(passenger);
        yield return ShoreJourneyMove(land, ActionState.Succeeded, passenger);
        Assert.That(passenger.Tile, Is.SameAs(land), "Passenger must leave water after the navy has departed.");
        Assert.That(passenger.MovesRemaining, Is.EqualTo(passengerMoves - passengerSailCost - landCost), "Charge actual sailing and land costs; never reset moves.");
        Assert.That(navy.Tile, Is.SameAs(navyDestination), "Passenger landfall must not move the departed navy.");
        Assert.That(navy.MovesRemaining, Is.EqualTo(navyMoves - sailCost - departureCost));
        Assert.That(stranded.GetAllArmies(), Is.Empty);
        Assert.That(land.GetAllArmies(), Is.EqualTo(new[] { passenger }));
        Assert.That(openWater.GetAllArmies(), Is.Empty);
        foreach (var army in new[] { passenger, navy })
        {
            Assert.That(player.GetArmies().Count(a => ReferenceEquals(a, army)), Is.EqualTo(1));
            Assert.That(map.Cast<Tile>().Sum(t => t.GetAllArmies().Count(a => ReferenceEquals(a, army))), Is.EqualTo(1));
        }
        Assert.That(manager.ControllerProvider, Is.SameAs(provider));
        Assert.That(Game.Current.GetCurrentPlayer(), Is.SameAs(player), "No EndTurn/refill belongs in this journey.");
        var final = ShoreJourneySnapshot();
        Assert.That(JToken.DeepEquals(random, final["Random"]), Is.True);
        Assert.That(JToken.DeepEquals(locations, final["World"]["Locations"]), Is.True);
        unity.GameMenu.Open();
        Assert.That(unity.GameMenu.IsOpen, Is.True);
        unity.GameMenu.Cancel();
        Assert.That(unity.GameMenu.IsOpen, Is.False);
        manager.DeselectArmies();
        yield return ShoreJourneyTerminal(manager.ControllerProvider.CommandController.GetLastCommand(), ActionState.Succeeded);
        Assert.That(Game.Current.ArmiesSelected(), Is.False);
        Assert.That(passenger.MovesRemaining, Is.EqualTo(passengerMoves - passengerSailCost - landCost));
    }

    private IEnumerator ShoreJourneySelect(params Army[] armies)
    {
        manager.SelectArmies(armies.ToList());
        yield return ShoreJourneyTerminal(manager.ControllerProvider.CommandController.GetLastCommand(), ActionState.Succeeded);
        Assert.That(Game.Current.GetSelectedArmies(), Is.EquivalentTo(armies));
    }

    private IEnumerator ShoreJourneyMove(Tile target, ActionState expected, params Army[] armies)
    {
        Assert.That(armies.All(a => a.Tile.IsNeighbor(target)), Is.True);
        manager.MoveSelectedArmies(target.X, target.Y);
        var command = manager.ControllerProvider.CommandController.GetLastCommand() as MoveOnceCommand;
        Assert.That(command, Is.Not.Null);
        Assert.That(command.Armies, Is.EquivalentTo(armies));
        Assert.That(command.X, Is.EqualTo(target.X));
        Assert.That(command.Y, Is.EqualTo(target.Y));
        yield return ShoreJourneyTerminal(command, expected);
    }

    private IEnumerator ShoreJourneyTerminal(Command command, ActionState expected)
    {
        Assert.That(command, Is.Not.Null);
        yield return WaitFor(() => command.Result != ActionState.NotStarted && command.Result != ActionState.InProgress, State);
        TestContext.WriteLine($"Shore command {command.Id} {command.GetType().Name}: {command.Result}; {State()}");
        Assert.That(command.Result, Is.EqualTo(expected), command.ToString());
        yield return WaitFor(() => unity.LastCommandId == command.Id &&
            !manager.ControllerProvider.CommandController.CommandExists(unity.LastCommandId + 1), State);
        yield return ShoreJourneyReady();
    }

    private IEnumerator ShoreJourneyReady()
    {
        yield return WaitFor(() => input.InputMode == InputMode.Game && input.CanAcceptGameplayInput &&
            unity.ExecutionMode == ExecutionMode.Running &&
            !manager.ControllerProvider.CommandController.CommandExists(unity.LastCommandId + 1), State);
    }

    private static JObject ShoreJourneySnapshot()
    {
        var snapshot = JObject.FromObject(Game.Current.Snapshot());
        snapshot.Remove("Timestamp");
        return snapshot;
    }
}
