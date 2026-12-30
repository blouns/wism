using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Wism.Client.AI.Framework;
using Wism.Client.Commands;
using Wism.Client.Commands.Armies;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.Controller;

[TestFixture]
public class CarrierMovementJourneyTests
{
    private ControllerProvider controllers;
    private Player player;

    [SetUp]
    public void Setup()
    {
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        Game.CreateDefaultGame("TestWorld");
        controllers = TestUtilities.CreateControllerProvider();
        player = Game.Current.GetCurrentPlayer();
        foreach (var tile in World.Current.Map)
        {
            tile.Terrain = MapBuilder.TerrainKinds["Water"];
            tile.City = null;
        }
    }

    [TestCase("0xA007", 2)]
    [TestCase("0x9D07", 2)]
    [TestCase("0xA407", 1)]
    [TestCase(null, 1)]
    [TestCase("0xFF07", 1)]
    public void ImportedNavyUsesDestinationClassEvenWithoutAdjacentLand(string word, int cost)
    {
        var origin = World.Current.Map[2, 2];
        var target = World.Current.Map[2, 3];
        var navy = player.ConscriptArmy(ArmyInfo.GetArmyInfo("Navy"), origin);
        var stack = new List<Army> { navy };
        target.ImportedShore = Wism.Client.Factories.GameFactory.ClassicShore(word);
        Assert.That(navy.GetEffectiveMovementCost(target), Is.EqualTo(1));
        Game.Current.ModKitSelection = new Wism.Client.Data.Entities.ModKitSelectionEntity { ModRootId = "warlords-classic" };
        navy.MovesRemaining = cost - 1;
        var route = new List<Tile> { origin, target };
        Assert.That(Game.Current.MovementCoordinator.HasSufficientMovesPath(stack, route, target), Is.False);
        navy.MovesRemaining = cost;
        Assert.That(Game.Current.MovementCoordinator.HasSufficientMovesPath(stack, route, target), Is.True);
        Assert.That(Move(stack, target).Result, Is.EqualTo(ActionState.Succeeded));
        Assert.That(navy.MovesRemaining, Is.Zero);
    }

    private static IEnumerable<TestCaseData> ImportedFlights()
    {
        foreach (var (terrain, cost) in new[] {
            ("Road", 1), ("Bridge", 1), ("Castle", 1), ("Forest", 2), ("Grass", 2),
            ("Hill", 2), ("Water", 2), ("Marsh", 2), ("Tower", 2), ("Ruins", 2), ("Mountain", 3) })
        foreach (var type in new[] { "Pegasus", "Griffins", "Dragons" })
        foreach (var mounted in new[] { false, true })
            yield return new TestCaseData(terrain, cost, type, mounted);
    }

    [TestCaseSource(nameof(ImportedFlights))]
    public void ImportedFlightUsesSameBudgetForPreviewAndEntry(string terrain, int cost, string type, bool mounted)
    {
        Game.Current.ModKitSelection = new Wism.Client.Data.Entities.ModKitSelectionEntity { ModRootId = "warlords-classic" };
        var origin = World.Current.Map[2, 2];
        origin.Terrain = MapBuilder.TerrainKinds["Road"];
        var target = World.Current.Map[2, 3];
        target.Terrain = MapBuilder.TerrainKinds[terrain];
        var stack = new List<Army>();
        if (mounted) stack.Add(player.HireHero(origin));
        var flyer = player.ConscriptArmy(ArmyInfo.GetArmyInfo(type), origin);
        stack.Add(flyer);
        Select(stack);
        var route = new List<Tile> { origin, target };
        var movement = Game.Current.MovementCoordinator;
        Assert.That(movement.GetMovesToTarget(stack, route, target), Is.EqualTo(cost));
        flyer.MovesRemaining = cost - 1;
        Assert.That(movement.HasSufficientMovesPath(stack, route, target), Is.False);
        flyer.MovesRemaining = cost;
        Assert.That(movement.HasSufficientMovesPath(stack, route, target), Is.True);
        Assert.That(Move(stack, target).Result, Is.EqualTo(ActionState.Succeeded));
        Assert.That(flyer.MovesRemaining, Is.Zero);
        AssertMembership(stack, target);
    }

    [TestCase("Forest", 2)]
    [TestCase("Hill", 2)]
    [TestCase("Water", 2)]
    [TestCase("Road", 1)]
    [TestCase("Castle", 1)]
    public void MountedFlightUsesCarrierBudgetAndExactTerrainCost(string terrain, int cost)
    {
        var stack = Mounted(8);
        var target = World.Current.Map[2, 3];
        target.Terrain = MapBuilder.TerrainKinds[terrain];
        Select(stack);
        var rng = Rng();
        var move = Move(stack, target);
        Assert.That(move.Result, Is.EqualTo(ActionState.Succeeded));
        Assert.That(stack[0].MovesRemaining, Is.Zero);
        Assert.That(stack[1].MovesRemaining, Is.EqualTo(8 - cost));
        Assert.That(Game.Current.GetSelectedArmies(), Is.EquivalentTo(stack), "A zero-move passenger must not force reselection.");
        Assert.That(Game.Current.MovementCoordinator.GetMovesToTarget(stack,
            new List<Tile> { World.Current.Map[2, 2], target }, target), Is.EqualTo(cost));
        Assert.That(Rng(), Is.EqualTo(rng));
        AssertMembership(stack, target);
    }

    [TestCase(0)]
    [TestCase(1)]
    public void MountedFlightStopsWhenCarrierCannotPayTwo(int budget)
    {
        var stack = Mounted(budget);
        var target = World.Current.Map[2, 3];
        target.Terrain = MapBuilder.TerrainKinds["Forest"];
        Select(stack);
        var rng = Rng();
        Assert.That(Move(stack, target).Result, Is.EqualTo(ActionState.Failed));
        Assert.That(stack[1].MovesRemaining, Is.EqualTo(budget));
        Assert.That(stack[0].MovesRemaining, Is.Zero);
        AssertMembership(stack, World.Current.Map[2, 2]);
        Assert.That(Rng(), Is.EqualTo(rng));
    }

    [Test]
    public void MountedCommandsContinueWithoutReselectionUntilCarrierExhausts()
    {
        var stack = Mounted(4);
        Select(stack);
        foreach (var y in new[] { 3, 4 })
        {
            var target = World.Current.Map[2, y];
            target.Terrain = MapBuilder.TerrainKinds["Forest"];
            Assert.That(Move(stack, target).Result, Is.EqualTo(ActionState.Succeeded));
            if (y == 3) Assert.That(Game.Current.GetSelectedArmies(), Is.EquivalentTo(stack));
        }
        Assert.That(stack[1].MovesRemaining, Is.Zero);
        Select(stack);
        Assert.That(Move(stack, World.Current.Map[2, 5]).Result, Is.EqualTo(ActionState.Failed));
        Assert.That(stack[1].MovesRemaining, Is.Zero);
        AssertMembership(stack, World.Current.Map[2, 4]);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void NavyMixedRouteKeepsSelectionAndDebitsOceanOrCoast(bool coastal)
    {
        var origin = World.Current.Map[2, 2];
        var navy = player.ConscriptArmy(ArmyInfo.GetArmyInfo("Navy"), origin);
        var first = player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), origin);
        var second = player.ConscriptArmy(ArmyInfo.GetArmyInfo("HeavyInfantry"), origin);
        navy.MovesRemaining = 9;
        first.MovesRemaining = 0;
        second.MovesRemaining = 1;
        if (coastal)
            foreach (var tile in World.Current.Map)
                if (tile.X != 2) tile.Terrain = MapBuilder.TerrainKinds["Road"];
        var stack = new List<Army> { first, navy, second };
        Select(stack);
        var destination = World.Current.Map[2, 4];
        var rng = Rng();
        var move = Move(stack, destination);
        Assert.That(move.Result, Is.EqualTo(ActionState.Succeeded));
        Assert.That(navy.MovesRemaining, Is.EqualTo(coastal ? 5 : 7));
        Assert.That(first.MovesRemaining, Is.Zero);
        Assert.That(second.MovesRemaining, Is.Zero);
        Assert.That(Game.Current.GetSelectedArmies(), Is.EquivalentTo(stack));
        Assert.That(Move(stack, World.Current.Map[2, 5]).Result, Is.EqualTo(ActionState.Succeeded));
        Assert.That(navy.MovesRemaining, Is.EqualTo(coastal ? 3 : 6));
        Assert.That(Rng(), Is.EqualTo(rng));
        AssertMembership(stack, World.Current.Map[2, 5]);
    }

    [Test]
    public void SplitRegroupDoesNotRefillAndUnmountedHeroStillNeedsMoves()
    {
        var stack = Mounted(6);
        Select(stack);
        var target = World.Current.Map[2, 3];
        target.Terrain = MapBuilder.TerrainKinds["Road"];
        Assert.That(Move(stack, target).Result, Is.EqualTo(ActionState.Succeeded));
        Assert.That(new DeselectArmyCommand(controllers.ArmyController, stack).Execute(), Is.EqualTo(ActionState.Succeeded));
        var heroOnly = new List<Army> { stack[0] };
        Select(heroOnly);
        var land = World.Current.Map[2, 4];
        land.Terrain = MapBuilder.TerrainKinds["Road"];
        Assert.That(Move(heroOnly, land).Result, Is.EqualTo(ActionState.Failed));
        Select(stack);
        Assert.That(stack[1].MovesRemaining, Is.EqualTo(5));
        Assert.That(Move(stack, land).Result, Is.EqualTo(ActionState.Succeeded));
        Assert.That(stack[1].MovesRemaining, Is.EqualTo(4));
        Assert.That(stack[0].MovesRemaining, Is.Zero);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void NavyExhaustionStillStopsRealCommand(bool coastal)
    {
        var origin = World.Current.Map[2, 2];
        var navy = player.ConscriptArmy(ArmyInfo.GetArmyInfo("Navy"), origin);
        var passenger = player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), origin);
        var stack = new List<Army> { passenger, navy };
        navy.MovesRemaining = coastal ? 2 : 1;
        passenger.MovesRemaining = 0;
        if (coastal)
            foreach (var tile in World.Current.Map)
                if (tile.X != 2) tile.Terrain = MapBuilder.TerrainKinds["Road"];
        Select(stack);
        Assert.That(Move(stack, World.Current.Map[2, 3]).Result, Is.EqualTo(ActionState.Succeeded));
        Assert.That(navy.MovesRemaining, Is.Zero);
        Select(stack);
        Assert.That(Move(stack, World.Current.Map[2, 4]).Result, Is.EqualTo(ActionState.Failed));
        Assert.That(navy.MovesRemaining, Is.Zero);
        AssertMembership(stack, World.Current.Map[2, 3]);
    }

    [Test]
    public void ExtraGroundTroopCannotBorrowFlyingBudget()
    {
        var stack = Mounted(8);
        var foot = player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), stack[0].Tile);
        foot.MovesRemaining = 0;
        stack.Add(foot);
        var land = World.Current.Map[2, 3];
        land.Terrain = MapBuilder.TerrainKinds["Road"];
        Select(stack);
        Assert.That(Move(stack, land).Result, Is.EqualTo(ActionState.Failed));
        Assert.That(stack[1].MovesRemaining, Is.EqualTo(8));
        AssertMembership(stack, World.Current.Map[2, 2]);
    }

    [Test]
    public void DisembarkedPassengerStillNeedsOwnLandBudget()
    {
        var origin = World.Current.Map[2, 2];
        var navy = player.ConscriptArmy(ArmyInfo.GetArmyInfo("Navy"), origin);
        var passenger = player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), origin);
        passenger.MovesRemaining = 0;
        navy.MovesRemaining = 8;
        var stack = new List<Army> { passenger, navy };
        Select(stack);
        Assert.That(Move(stack, World.Current.Map[2, 3]).Result, Is.EqualTo(ActionState.Succeeded));
        Assert.That(new DeselectArmyCommand(controllers.ArmyController, stack).Execute(), Is.EqualTo(ActionState.Succeeded));
        var land = World.Current.Map[2, 4];
        land.Terrain = MapBuilder.TerrainKinds["Road"];
        Select(new List<Army> { passenger });
        Assert.That(Move(new List<Army> { passenger }, land).Result, Is.EqualTo(ActionState.Failed));
        Assert.That(navy.Tile, Is.SameAs(World.Current.Map[2, 3]));
        Assert.That(navy.MovesRemaining, Is.EqualTo(7));
    }

    [Test]
    public void MountedPathAffordabilityUsesEachCarrierStepNotHeroMinimum()
    {
        var stack = Mounted(3);
        var road = World.Current.Map[2, 3];
        road.Terrain = MapBuilder.TerrainKinds["Road"];
        var forest = World.Current.Map[2, 4];
        forest.Terrain = MapBuilder.TerrainKinds["Forest"];
        var path = new List<Tile> { stack[0].Tile, road, forest };
        Assert.That(Game.Current.MovementCoordinator.HasSufficientMovesPath(stack, path, forest), Is.True);
        Assert.That(stack[1].MovesRemaining, Is.EqualTo(3), "Preview must not debit anything.");
        stack[1].MovesRemaining = 2;
        Assert.That(Game.Current.MovementCoordinator.HasSufficientMovesPath(stack, path, forest), Is.False);
    }

    [Test]
    public void UnmountedFlyerRetainsExistingOnePointCost()
    {
        var flyer = player.ConscriptArmy(ArmyInfo.GetArmyInfo("Griffins"), World.Current.Map[2, 2]);
        flyer.MovesRemaining = 4;
        var stack = new List<Army> { flyer };
        var target = World.Current.Map[2, 3];
        target.Terrain = MapBuilder.TerrainKinds["Forest"];
        Select(stack);
        Assert.That(Move(stack, target).Result, Is.EqualTo(ActionState.Succeeded));
        Assert.That(flyer.MovesRemaining, Is.EqualTo(3));
    }

    [Test]
    public void MountedAiPreflightDoesNotQueueTwoPointStepWithOneMove()
    {
        var stack = Mounted(1);
        var target = World.Current.Map[2, 3];
        target.Terrain = MapBuilder.TerrainKinds["Forest"];
        var commands = new List<ICommandAction>();
        var utilities = typeof(AiController).Assembly.GetType("Wism.Client.AI.Framework.AiUtilities", true);
        var generate = utilities.GetMethod("GenerateMoveCommands", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
        Assert.That(generate, Is.Not.Null);
        ((IEnumerable<ICommandAction>)generate.Invoke(null, new object[]
            { controllers.ArmyController, stack, commands, target, null, null })).ToList();
        Assert.That(commands, Is.Empty);
        Assert.That(stack[1].MovesRemaining, Is.EqualTo(1));
        Assert.That(stack[0].MovesRemaining, Is.Zero);
        AssertMembership(stack, World.Current.Map[2, 2]);
    }

    private List<Army> Mounted(int budget)
    {
        var origin = World.Current.Map[2, 2];
        origin.Terrain = MapBuilder.TerrainKinds["Road"];
        var hero = player.HireHero(origin);
        var carrier = player.ConscriptArmy(ArmyInfo.GetArmyInfo("Griffins"), origin);
        hero.MovesRemaining = 0;
        carrier.MovesRemaining = budget;
        return new List<Army> { hero, carrier };
    }

    private void Select(List<Army> stack)
    {
        if (Game.Current.ArmiesSelected())
            Assert.That(new DeselectArmyCommand(controllers.ArmyController, Game.Current.GetSelectedArmies()).Execute(), Is.EqualTo(ActionState.Succeeded));
        Assert.That(new SelectArmyCommand(controllers.ArmyController, stack).Execute(), Is.EqualTo(ActionState.Succeeded));
    }

    private MoveOnceCommand Move(List<Army> stack, Tile target)
    {
        var command = new MoveOnceCommand(controllers.ArmyController, stack, target.X, target.Y);
        for (var tick = 0; tick < 16; tick++)
            if (command.Execute() != ActionState.InProgress) return command;
        Assert.Fail("Movement did not terminate within sixteen real command executions.");
        return command;
    }

    private static string Rng() => JsonConvert.SerializeObject(Game.Current.Snapshot().Random);

    private static void AssertMembership(List<Army> stack, Tile target)
    {
        foreach (var army in stack)
        {
            Assert.That(army.Tile, Is.SameAs(target));
            Assert.That(World.Current.Map.Cast<Tile>().Sum(tile => tile.GetAllArmies().Count(a => a.Id == army.Id)), Is.EqualTo(1));
            Assert.That(army.Player.GetArmies().Count(a => a.Id == army.Id), Is.EqualTo(1));
        }
    }
}
