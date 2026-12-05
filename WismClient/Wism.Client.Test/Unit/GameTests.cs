using System.Collections.Generic;
using NUnit.Framework;
using Wism.Client.Core;
using Wism.Client.Factories;
using Wism.Client.MapObjects;
using Wism.Client.Modules.Infos;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.Unit;

[TestFixture]
public class GameTests
{
    [Test]
    public void EndTurn_Multiplayer_NextPlayersTurn()
    {
        // Assemble
        System.Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        Wism.Client.Factories.GameFactory.Create(TestGameFactory.CreateDefaultNewGameSettings(TestUtilities.DefaultTestWorld));
        Assert.That(Game.Current.Players.TrueForAll(player => !player.IsDead && player.GetCities().Count == 1), Is.True);
        var player1 = Game.Current.Players[0];
        var player2 = Game.Current.Players[1];

        // Act
        Game.Current.EndTurn();

        // Assert
        Assert.That(Game.Current.GetCurrentPlayer(), Is.EqualTo(player2),
            "Current player is incorrect.");
    }

    [Test]
    public void StartTurn_NoCities_Gameover()
    {
        // Assemble
        Game.CreateDefaultGame();
        var snapshot = Game.Current.Snapshot();
        snapshot.CurrentPlayerIndex = 1;
        snapshot.GameState = GameState.StartingTurn;
        GameFactory.Load(snapshot);
        var player2 = Game.Current.Players[1];
        Assert.That(player2.GetCities(), Is.Empty);
        Assert.That(player2.IsDead, Is.False);

        // A loaded cityless seat must still be eliminated without an earlier EndTurn.
        Game.Current.StartTurn();

        // Assert
        Assert.That(Game.Current.GetCurrentPlayer(), Is.EqualTo(player2),
            "Current player is incorrect.");
        Assert.That(player2.IsDead, Is.True, "Player should be dead.");
    }

    [Test]
    public void StartTurn_NoCities_RemovesEliminatedPlayerArmiesFromBoard()
    {
        // Assemble
        Game.CreateDefaultGame();
        var player2 = Game.Current.Players[1];
        var tile = World.Current.Map[3, 3];
        var army = player2.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), tile);
        var armyId = army.Id;
        var snapshot = Game.Current.Snapshot();
        snapshot.CurrentPlayerIndex = 1;
        snapshot.GameState = GameState.StartingTurn;
        GameFactory.Load(snapshot);
        player2 = Game.Current.Players[1];
        tile = World.Current.Map[3, 3];
        army = player2.GetArmies().Find(item => item.Id == armyId);
        Assert.That(army, Is.Not.Null);
        Assert.That(player2.IsDead, Is.False);

        // Resolve the loaded army instance, not a stale pre-load object.
        Game.Current.StartTurn();

        // Assert
        Assert.That(player2.IsDead, Is.True, "Player should be dead.");
        Assert.That(player2.GetArmies(), Is.Empty, "Eliminated player should have no tracked armies.");
        Assert.That(tile.MusterArmy(), Does.Not.Contain(army), "Eliminated player army should leave the board.");
        Assert.That(army.IsDead, Is.True, "Eliminated player army should be marked dead.");
    }

    [Test]
    public void EndTurn_CommitsStaleVisitingArmiesBeforeNextPlayerActs()
    {
        // Assemble
        System.Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        Wism.Client.Factories.GameFactory.Create(TestGameFactory.CreateDefaultNewGameSettings(TestUtilities.DefaultTestWorld));
        Assert.That(Game.Current.Players.TrueForAll(player => !player.IsDead && player.GetCities().Count == 1), Is.True);
        var player = Game.Current.Players[0];
        var tile = World.Current.Map[2, 2];
        var army = player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), tile);
        tile.RemoveArmies(new List<Army> { army });
        tile.AddVisitingArmies(new List<Army> { army });

        // Act
        Game.Current.EndTurn();

        // Assert
        Assert.That(tile.HasVisitingArmies(), Is.False, "No visitor should survive a turn boundary.");
        Assert.That(tile.GetAllArmies(), Does.Contain(army), "Visitor should be committed as a normal stationed army.");
        Assert.That(army.Tile, Is.EqualTo(tile));
    }

    [Test]
    public void CompletedBattle_KeepsAttackingVisitorsSelectedUntilResolved()
    {
        // Assemble
        Game.CreateDefaultGame();
        var player = Game.Current.Players[0];
        var tile = World.Current.Map[2, 2];
        var army = player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), tile);
        var selected = new List<Army> { army };

        // Act
        Game.Current.SelectArmies(selected);
        Game.Current.Transition(GameState.CompletedBattle);

        // Assert
        Assert.That(Game.Current.ArmiesSelected(), Is.True);
        Assert.That(Game.Current.GetSelectedArmies(), Is.EquivalentTo(selected));
        Assert.That(tile.VisitingArmies, Is.EquivalentTo(selected));
    }
}
