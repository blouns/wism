using NUnit.Framework;
using Wism.Client.Core;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.Controller;

[TestFixture]
public class GameControllerTests
{
    [Test]
    public void EndTurn_Player1Test()
    {
        // Assemble
        var gameController = TestUtilities.CreateGameController();
        System.Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        Wism.Client.Factories.GameFactory.Create(TestGameFactory.CreateDefaultNewGameSettings(TestUtilities.DefaultTestWorld));
        Assert.That(Game.Current.Players.TrueForAll(player => !player.IsDead && player.GetCities().Count == 1), Is.True);
        var player1 = Game.Current.Players[0];
        var player2 = Game.Current.Players[1];

        // Act
        gameController.EndTurn();

        // Assert
        Assert.That(Game.Current.GetCurrentPlayer(), Is.EqualTo(player2),
            "Current player is incorrect.");
    }

    [Test]
    public void EndTurn_Player2Test()
    {
        // Assemble
        var gameController = TestUtilities.CreateGameController();
        System.Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        Wism.Client.Factories.GameFactory.Create(TestGameFactory.CreateDefaultNewGameSettings(TestUtilities.DefaultTestWorld));
        Assert.That(Game.Current.Players.TrueForAll(player => !player.IsDead && player.GetCities().Count == 1), Is.True);
        var player1 = Game.Current.Players[0];
        var player2 = Game.Current.Players[1];

        // Act
        gameController.EndTurn();
        Assert.That(Game.Current.GetCurrentPlayer(), Is.SameAs(player2));
        Assert.That(Game.Current.GameState, Is.EqualTo(GameState.StartingTurn));
        Assert.That(player1.IsDead || player2.IsDead, Is.False);
        gameController.EndTurn();

        // Assert
        Assert.That(Game.Current.GetCurrentPlayer(), Is.EqualTo(player1),
            "Current player is incorrect.");
        Assert.That(Game.Current.GameState, Is.EqualTo(GameState.StartingTurn));
        Assert.That(player1.IsDead || player2.IsDead, Is.False);
    }

    [Test]
    public void EndTurn_GameOver_Player1Win()
    {
        // Assemble
        var gameController = TestUtilities.CreateGameController();
        System.Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        Wism.Client.Factories.GameFactory.Create(TestGameFactory.CreateDefaultNewGameSettings(TestUtilities.DefaultTestWorld));
        Assert.That(Game.Current.Players.TrueForAll(player => !player.IsDead && player.GetCities().Count == 1), Is.True);
        var player1 = Game.Current.Players[0];
        var player2 = Game.Current.Players[1];
        player2.IsDead = true;

        // Act
        gameController.EndTurn();

        // Assert
        Assert.That(Game.Current.GetCurrentPlayer(), Is.EqualTo(player1),
            "Current player is incorrect.");
        Assert.That(Game.Current.GameState, Is.EqualTo(GameState.GameOver),
            "Game should be over after last player dies (one player left).");
        Assert.That(player1.IsDead, Is.False);
        Assert.That(player2.IsDead, Is.True);
        Assert.That(Game.Current.VictoryOutcome.OutcomeKind, Is.EqualTo(VictoryOutcomeKind.Conquest));
        Assert.That(Game.Current.VictoryOutcome.WinnerClanShortName, Is.EqualTo(player1.Clan.ShortName));
    }
}
