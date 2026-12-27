using System.Linq;
using NUnit.Framework;
using Wism.Client.AI.Framework;
using Wism.Client.Commands.Players;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.AI;

[TestFixture, NonParallelizable]
public class RallyArrivalEndTurnTests
{
    [TestCase(false, false, true)]
    [TestCase(true, false, false)]
    [TestCase(false, true, false)]
    public void LeaveConquestToNormalTurnResolution(bool retainsCity, bool ignoreGameOver, bool endNow)
    {
        var cp = TestUtilities.CreateControllerProvider();
        Assert.That(TestUtilities.NewGame(cp, TestUtilities.DefaultTestWorld), Is.EqualTo(ActionState.Succeeded));
        Assert.That(TestUtilities.StartTurn(cp), Is.EqualTo(ActionState.Succeeded));
        var game = Game.Current;
        var player = game.GetCurrentPlayer();
        player.IsHuman = false;
        var enemy = game.Players.Single(p => p != player);
        game.IgnoreGameOver = ignoreGameOver;
        var map = World.Current.Map;
        for (var x = 18; x <= 34; x++) map[x, 8].Terrain = MapBuilder.TerrainKinds["Road"];
        var infantry = ArmyInfo.GetArmyInfo("LightInfantry");
        player.ConscriptArmy(infantry, map[18, 8]);
        player.ConscriptArmy(infantry, map[19, 8]);
        var survivor = enemy.ConscriptArmy(infantry, map[34, 8]);
        if (!retainsCity)
            foreach (var city in enemy.GetCities().ToArray()) player.ClaimCity(city);
        Assert.That(enemy.GetCities().Any(), Is.EqualTo(retainsCity));
        Assert.That(enemy.IsDead || survivor.IsDead, Is.False);
        var provider = WarlordsClassicAiFactory.CreateCommandProvider(cp,
            TestUtilities.CreateLogFactory().CreateLogger(), game.PathingStrategy, aiProfile: "tactical");
        provider.GenerateCommands();
        var batch = provider.GetBufferedCommands();
        Assert.That(batch, Is.Not.Empty);
        Assert.That(batch.Count == 1 && batch[0] is EndTurnCommand, Is.EqualTo(endNow));
        if (!endNow) return;
        Assert.That(game.GameState, Is.Not.EqualTo(GameState.GameOver));
        Assert.That(batch[0].Execute(), Is.EqualTo(ActionState.Succeeded));
        Assert.That(game.GameState, Is.EqualTo(GameState.GameOver));
        Assert.That(game.VictoryOutcome.WinnerClanShortName, Is.EqualTo(player.Clan.ShortName));
    }
}
