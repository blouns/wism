using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Wism.Client.Commands.Cities;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules.Infos;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.Unit;

[TestFixture, NonParallelizable]
public class NextArmyQueueRegressionTests
{
    private Player player;

    [SetUp]
    public void Setup()
    {
        Game.CreateDefaultGame(TestUtilities.DefaultTestWorld);
        Game.Current.Transition(GameState.Ready);
        player = Game.Current.GetCurrentPlayer();
    }

    private Army Add(int x, int y, string kind = "Cavalry") =>
        player.ConscriptArmy(ArmyInfo.GetArmyInfo(kind), World.Current.Map[x, y]);

    // Pin a stale scheduler snapshot without depending on HashSet iteration order.
    private static void Queue(params Tile[] tiles)
    {
        var field = typeof(Game).GetField("nextArmyQueue", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(field, Is.Not.Null);
        field.SetValue(Game.Current, new List<Tile>(tiles));
    }

    private static void Relocate(Army army, Tile target)
    {
        var stack = new List<Army> { army };
        army.Tile.RemoveArmies(stack);
        target.AddArmies(stack);
        Assert.That(army.Tile, Is.SameAs(target));
    }

    [Test]
    public void Next_StaleOldTileFindsMovedCavalryOnFirstCall()
    {
        var army = Add(2, 2);
        var old = army.Tile;
        Queue(old);
        Relocate(army, World.Current.Map[3, 2]);
        army.MovesRemaining = 7;
        Assert.That(old.GetAllArmies(), Is.Empty);
        Assert.That(Game.Current.SelectNextArmy(), Is.True, "One call must refresh the exhausted stale queue.");
        Assert.That(Game.Current.GetSelectedArmies(), Is.EqualTo(new[] { army }));
        Assert.That(army.MovesRemaining, Is.EqualTo(7));
    }

    [Test]
    public void Next_StaleQueueAfterActualCaptureFindsNewCityTile()
    {
        var provider = TestUtilities.CreateControllerProvider();
        TestUtilities.NewGame(provider, TestUtilities.DefaultTestWorld);
        TestUtilities.StartTurn(provider);
        player = Game.Current.GetCurrentPlayer();
        foreach (var existing in player.GetArmies()) existing.MovesRemaining = 0;
        var origin = World.Current.Map[6, 4];
        var city = World.Current.Map[7, 4].City;
        var army = Add(6, 4);
        army.MovesRemaining = 8;
        Game.Current.SelectArmies(new List<Army> { army });
        Queue(origin);
        var result = TestUtilities.ExecuteCommandUntilDone(provider.CommandController,
            new CaptureCityCommand(provider.CityController, player, new List<Army> { army }, city));
        Assert.That(result, Is.EqualTo(ActionState.Succeeded));
        Assert.That(city.Player, Is.SameAs(player));
        Assert.That(army.Tile, Is.Not.SameAs(origin));
        Assert.That(army.MovesRemaining, Is.GreaterThan(0));
        Assert.That(Game.Current.SelectNextArmy(), Is.True);
        Assert.That(Game.Current.GetSelectedArmies(), Does.Contain(army));
    }

    [TestCase("Quit")]
    [TestCase("Defend")]
    [TestCase("Exhausted")]
    [TestCase("Dead")]
    public void Next_StaleIneligibleEntryCannotHideFreshEligibleArmy(string state)
    {
        var stale = Add(2, 2);
        var old = stale.Tile;
        if (state == "Quit")
        {
            Game.Current.SelectArmies(new List<Army> { stale });
            Game.Current.QuitSelectedArmies();
        }
        else if (state == "Defend") stale.Defend();
        else if (state == "Exhausted") stale.MovesRemaining = 0;
        else stale.Kill();
        var fresh = Add(3, 2);
        Queue(old);
        Assert.That(Game.Current.SelectNextArmy(), Is.True);
        Assert.That(Game.Current.GetSelectedArmies(), Is.EqualTo(new[] { fresh }));
    }

    [TestCase("Quit")]
    [TestCase("Defend")]
    [TestCase("Exhausted")]
    [TestCase("Dead")]
    public void Next_FinalIneligibleCycleReturnsFalseRepeatedly(string state)
    {
        var army = Add(2, 2);
        var old = army.Tile;
        if (state == "Quit")
        {
            Game.Current.SelectArmies(new List<Army> { army });
            Game.Current.QuitSelectedArmies();
        }
        else if (state == "Defend") army.Defend();
        else if (state == "Exhausted") army.MovesRemaining = 0;
        else army.Kill();
        Queue(old);
        for (var i = 0; i < 3; i++)
        {
            Assert.That(Game.Current.SelectNextArmy(), Is.False);
            Assert.That(Game.Current.ArmiesSelected(), Is.False);
        }
    }

    [Test]
    public void Next_EnemyOccupiesOldTile_SelectsOnlyCurrentPlayersNewTile()
    {
        var army = Add(2, 2);
        var old = army.Tile;
        Relocate(army, World.Current.Map[3, 2]);
        var enemy = Game.Current.Players[1].ConscriptArmy(ArmyInfo.GetArmyInfo("Cavalry"), old);
        Queue(old);
        Assert.That(Game.Current.SelectNextArmy(), Is.True);
        Assert.That(Game.Current.GetSelectedArmies(), Is.EqualTo(new[] { army }));
        Assert.That(old.GetAllArmies(), Does.Contain(enemy));
    }

    [Test]
    public void Next_EmptyWorldAndEnemyOnlyQueueReturnFalse()
    {
        Assert.That(Game.Current.SelectNextArmy(), Is.False);
        var enemy = Game.Current.Players[1].ConscriptArmy(ArmyInfo.GetArmyInfo("Cavalry"), World.Current.Map[2, 2]);
        Queue(enemy.Tile);
        Assert.That(Game.Current.SelectNextArmy(), Is.False);
        Assert.That(Game.Current.ArmiesSelected(), Is.False);
    }

    [Test]
    public void Next_ValidCachedEntryPrecedesRebuiltEntriesAndCycles()
    {
        var first = Add(2, 2);
        var second = Add(3, 2);
        Queue(second.Tile, first.Tile);
        Assert.That(Game.Current.SelectNextArmy(), Is.True);
        Assert.That(Game.Current.GetSelectedArmies(), Is.EqualTo(new[] { second }));
        Assert.That(Game.Current.SelectNextArmy(), Is.True);
        Assert.That(Game.Current.GetSelectedArmies(), Is.EqualTo(new[] { first }));
        Assert.That(Game.Current.SelectNextArmy(), Is.True);
        Assert.That(Game.Current.GetSelectedArmies().Single().Player, Is.SameAs(player));
    }

    [Test]
    public void Next_MountedStackKeepsExistingPerArmyEligibilityWithoutRefillingMoves()
    {
        var hero = player.HireHero(World.Current.Map[2, 2]);
        var carrier = Add(2, 2, "Griffins");
        hero.MovesRemaining = 0;
        carrier.MovesRemaining = 2;
        Queue(World.Current.Map[3, 2]);
        Assert.That(Game.Current.SelectNextArmy(), Is.True);
        Assert.That(Game.Current.GetSelectedArmies(), Is.EqualTo(new[] { carrier }),
            "Next retains its existing per-army filter; manual mounted travel is a separate contract.");
        Assert.That(hero.MovesRemaining, Is.Zero);
        Assert.That(carrier.MovesRemaining, Is.EqualTo(2));
        Game.Current.DeselectArmies();
        Game.Current.SelectArmies(new List<Army> { hero, carrier });
        var applicable = Game.Current.MovementCoordinator.GetArmiesWithApplicableMoves(
            new List<Army> { hero, carrier }, World.Current.Map[2, 3]);
        Assert.That(applicable, Is.EqualTo(new[] { carrier }));
        Assert.That(hero.MovesRemaining, Is.Zero);
    }

    [TestCase(GameState.MovingArmy)]
    [TestCase(GameState.CompletedBattle)]
    [TestCase(GameState.GameOver)]
    public void Next_NonSelectableStateDoesNotConsumeQueue(GameState state)
    {
        var army = Add(2, 2);
        Queue(army.Tile);
        Game.Current.Transition(state);
        Assert.That(Game.Current.SelectNextArmy(), Is.False);
        Assert.That(Game.Current.GameState, Is.EqualTo(state));
        Assert.That(army.MovesRemaining, Is.GreaterThan(0));
    }
}
