using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Wism.Client.Commands.Armies;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.Core.Armies;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.Unit;

[TestFixture, NonParallelizable]
public class HeroFlightBudgetTests
{
    [SetUp]
    public void Setup() => Game.CreateDefaultGame(TestUtilities.DefaultTestWorld);

    [TestCase(16)]
    [TestCase(18)]
    public void MountedTravel_StopsAtCarrierBudgetDespiteReselection(int budget)
    {
        System.Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        Wism.Client.Factories.GameFactory.Create(TestGameFactory.CreateDefaultNewGameSettings(TestUtilities.DefaultTestWorld));
        Assert.That(Game.Current.Players.All(player => !player.IsDead && player.GetCities().Count == 1), Is.True);
        var player = Game.Current.GetCurrentPlayer();
        var origin = World.Current.Map[2, 2];
        var hero = player.HireHero(origin);
        // Exercise the production override API, not a changed global Griffins definition.
        var carrier = player.ConscriptArmy(new ArmyInTraining
        {
            ArmyInfo = ArmyInfo.GetArmyInfo("Griffins"), Moves = budget,
            Strength = 6, Upkeep = 16, DisplayName = "Budget Griffins"
        }, origin);
        var stack = new List<Army> { hero, carrier };
        var controller = TestUtilities.CreateArmyController();
        var route = new[] { World.Current.Map[2, 3], World.Current.Map[3, 2], origin };
        Assert.That(route.All(tile => !tile.HasCity()), Is.True, "Mounted terrain costs must not be replaced by city costs.");
        route[0].Terrain = MapBuilder.TerrainKinds["Hill"];
        route[1].Terrain = MapBuilder.TerrainKinds["Forest"];
        origin.Terrain = MapBuilder.TerrainKinds["Grass"];
        var expectedHero = hero.MovesRemaining;
        var steps = budget / 2;
        for (var step = 0; step < steps; step++)
        {
            Assert.That(new SelectArmyCommand(controller, stack).Execute(), Is.EqualTo(ActionState.Succeeded));
            var next = route[step % route.Length];
            Assert.That(carrier.Tile.IsNeighbor(next), Is.True);
            var applicable = Game.Current.MovementCoordinator.GetArmiesWithApplicableMoves(stack, next);
            Assert.That(applicable, Is.EqualTo(new[] { carrier }));
            Assert.That(carrier.GetEffectiveMovementCost(next), Is.EqualTo(1), "Standalone flight retains its one-point cost.");
            Assert.That(Game.Current.MovementCoordinator.GetMovementCost(stack, carrier, next), Is.EqualTo(2));
            expectedHero = System.Math.Max(0, expectedHero - Game.Current.MovementCoordinator.GetMovementCost(stack, hero, next));
            Assert.That(controller.TryMove(stack, next), Is.EqualTo(MoveResult.Moved));
            Assert.That(carrier.MovesRemaining, Is.EqualTo(budget - (step + 1) * 2));
            // Current implementation debits riders too, then clamps; this is NOT a proposed new rule.
            Assert.That(hero.MovesRemaining, Is.EqualTo(expectedHero));
            Game.Current.DeselectArmies();
            Assert.That(carrier.Tile.GetAllArmies(), Is.EquivalentTo(stack));
        }
        Assert.That(hero.MovesRemaining, Is.Zero);
        Assert.That(new SelectArmyCommand(controller, stack).Execute(), Is.EqualTo(ActionState.Succeeded));
        var stoppedAt = carrier.Tile;
        Assert.That(controller.TryMove(stack, route[steps % route.Length]), Is.EqualTo(MoveResult.InsuffientMoves));
        Assert.That(stack.All(a => a.Tile == stoppedAt && a.MovesRemaining == 0), Is.True);
        Assert.That(new SelectArmyCommand(controller, new List<Army> { carrier }).Execute(), Is.EqualTo(ActionState.Succeeded));
        Assert.That(controller.TryMove(new List<Army> { carrier }, route[steps % route.Length]), Is.EqualTo(MoveResult.InsuffientMoves));
        Assert.That(carrier.MovesRemaining, Is.Zero, "Split/reselect must not refill a carrier.");
        Game.Current.EndTurn();
        Assert.That(carrier.MovesRemaining, Is.EqualTo(budget), "Current engine resets at owner's EndTurn.");
        Assert.That(hero.MovesRemaining, Is.EqualTo(hero.Moves));
        Assert.That(Game.Current.GetCurrentPlayer(), Is.Not.SameAs(player));
    }

    [Test]
    public void PathMovementCost_MatchesPerArmyMaximumAcrossStacksAndTerrain()
    {
        var player = Game.Current.GetCurrentPlayer();
        var origin = World.Current.Map[2, 2];
        var hero = player.HireHero(origin);
        var carrier = player.ConscriptArmy(ArmyInfo.GetArmyInfo("Griffins"), origin);
        var troop = player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), origin);
        var stacks = new[]
        {
            new List<Army> { hero }, new List<Army> { carrier }, new List<Army> { troop },
            new List<Army> { hero, carrier }, new List<Army> { carrier, hero },
            new List<Army> { hero, carrier, troop }
        };
        var tiles = new List<Tile>();
        var kinds = new[] { "Grass", "Hill", "Forest", "Mountain", "Road", "Marsh" }
            .Where(MapBuilder.TerrainKinds.ContainsKey).ToList();
        kinds.AddRange(MapBuilder.TerrainKinds.Keys.Where(k => !kinds.Contains(k)).OrderBy(k => k, System.StringComparer.Ordinal).Take(System.Math.Max(0, 6 - kinds.Count)));
        var map = World.Current.Map;
        var next = 0;
        for (var x = 0; x < map.GetLength(0) && next < kinds.Count; x++)
            for (var y = 0; y < map.GetLength(1) && next < kinds.Count; y++)
            {
                var tile = map[x, y];
                if (tile == origin || tile.HasCity() || tile.HasArmies()) continue;
                tile.Terrain = MapBuilder.TerrainKinds[kinds[next++]];
                tiles.Add(tile);
            }
        Tile cityTile = null;
        for (var x = 0; x < map.GetLength(0) && cityTile == null; x++)
            for (var y = 0; y < map.GetLength(1) && cityTile == null; y++)
                if (map[x, y].HasCity()) cityTile = map[x, y];
        if (cityTile != null) tiles.Add(cityTile);
        Assert.That(tiles.Count, Is.GreaterThanOrEqualTo(4));

        foreach (var stack in stacks)
            foreach (var tile in tiles)
                Assert.That(Wism.Client.Pathing.PathNode.GetMovementCost(tile, stack), Is.EqualTo(PerArmyMaximum(stack, tile)),
                    $"{string.Join("+", stack.Select(a => a.ShortName))} entering {tile.Terrain.ShortName} city={tile.HasCity()}");
    }

    // Frozen copy of the per-army formula before the mounted-flight check was hoisted per tile.
    private static int PerArmyMaximum(List<Army> stack, Tile tile)
    {
        var coordinator = Game.Current.MovementCoordinator;
        var s = coordinator.Strategies;
        return coordinator.GetArmiesWithApplicableMoves(stack, tile).Max(army =>
            s.Count == 3 &&
            s[0].GetType() == typeof(Wism.Client.Core.Armies.MovementStrategies.NavalMovementStrategy) &&
            s[1].GetType() == typeof(Wism.Client.Core.Armies.MovementStrategies.HeroFlightMovementStrategy) &&
            s[2].GetType() == typeof(Wism.Client.Core.Armies.MovementStrategies.StandardMovementStrategy) &&
            stack.All(a => a.GetType() == typeof(Army) || a.GetType() == typeof(Hero)) &&
            !s[0].IsRelevant(stack, tile) && s[1].IsRelevant(stack, tile) && army.CanFly
                ? (tile.HasCity() || tile.Terrain.ShortName == "Road" || tile.Terrain.ShortName == "Castle" ? 1 : 2)
                : army.GetEffectiveMovementCost(tile));
    }

    [Test]
    public void ExhaustedHero_CanRideButCannotWalkAfterSplitting()
    {
        var player = Game.Current.GetCurrentPlayer();
        var hero = player.HireHero(World.Current.Map[2, 2]);
        var carrier = player.ConscriptArmy(ArmyInfo.GetArmyInfo("Griffins"), hero.Tile);
        hero.MovesRemaining = 0;
        carrier.MovesRemaining = 3;
        var controller = TestUtilities.CreateArmyController();
        var stack = new List<Army> { hero, carrier };
        var next = World.Current.Map[2, 3];
        next.Terrain = MapBuilder.TerrainKinds["Hill"];
        Assert.That(Game.Current.MovementCoordinator.GetMovementCost(stack, carrier, next), Is.EqualTo(2));
        new SelectArmyCommand(controller, stack).Execute();
        Assert.That(controller.TryMove(stack, next), Is.EqualTo(MoveResult.Moved));
        Assert.That(carrier.MovesRemaining, Is.EqualTo(1));
        Game.Current.DeselectArmies();
        var solo = new List<Army> { hero };
        new SelectArmyCommand(controller, solo).Execute();
        Assert.That(controller.TryMove(solo, World.Current.Map[2, 2]), Is.EqualTo(MoveResult.InsuffientMoves));
        Assert.That(hero.MovesRemaining, Is.Zero);
        Assert.That(carrier.MovesRemaining, Is.EqualTo(1));
        Assert.That(hero.Tile, Is.SameAs(carrier.Tile));
    }

    [Test]
    public void TwoCarriers_UseLowestCarrierBudget_OrdinaryTroopDisablesHeroFlight()
    {
        var player = Game.Current.GetCurrentPlayer();
        var hero = player.HireHero(World.Current.Map[2, 2]);
        var first = player.ConscriptArmy(ArmyInfo.GetArmyInfo("Griffins"), hero.Tile);
        var second = player.ConscriptArmy(ArmyInfo.GetArmyInfo("Griffins"), hero.Tile);
        hero.MovesRemaining = 0;
        first.MovesRemaining = 4;
        second.MovesRemaining = 0;
        var target = World.Current.Map[2, 3];
        target.Terrain = MapBuilder.TerrainKinds["Forest"];
        var stack = new List<Army> { hero, first, second };
        var coordinator = Game.Current.MovementCoordinator;
        var applicable = coordinator.GetArmiesWithApplicableMoves(stack, target);
        Assert.That(applicable, Is.EquivalentTo(new[] { first, second }));
        Assert.That(coordinator.GetEffectiveMovesRemaining(applicable), Is.Zero);
        Assert.That(coordinator.HasSufficientMovesAdjacentTile(applicable, target), Is.False);
        stack.Add(player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), hero.Tile));
        Assert.That(coordinator.GetArmiesWithApplicableMoves(stack, target), Is.EquivalentTo(stack));
    }
}


