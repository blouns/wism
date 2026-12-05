using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Wism.Client.Commands.Cities;
using Wism.Client.Commands.Players;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.Data.Entities;
using Wism.Client.Factories;
using Wism.Client.MapObjects;
using Wism.Client.Modules.Infos;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.Unit;

[TestFixture, NonParallelizable]
public sealed class EndTurnEliminationTests
{
    private ControllerProvider provider;

    [TestCase(true, TestName = "EndTurn_LastCityRazed_HumanEliminatedAndConquestBeforeAiTurn")]
    [TestCase(false, TestName = "EndTurn_LastCityRazed_AiEliminatedAndConquestBeforeHumanTurn")]
    public void LastCityRazed_EliminatesAndLatchesConquestAtEndingBoundary(bool human)
    {
        CreateCampaign(human);
        var game = Game.Current;
        var ending = game.GetCurrentPlayer();
        var survivor = game.Players[1];
        var army = ending.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), ending.GetCities().Single().Tile);
        var armyTile = army.Tile;
        RazeOnlyCity();
        var rivalBefore = JsonConvert.SerializeObject(game.Snapshot().Players[1]);
        var randomBefore = JsonConvert.SerializeObject(game.Snapshot().Random);

        Assert.That(new EndTurnCommand(provider.GameController, ending).Execute(), Is.EqualTo(ActionState.Succeeded));

        Assert.Multiple(() =>
        {
            Assert.That(ending.IsDead, Is.True, "Elimination must not wait for this clan's next StartTurn.");
            Assert.That(ending.GetArmies(), Is.Empty);
            Assert.That(army.IsDead, Is.True);
            Assert.That(armyTile.GetAllArmies(), Does.Not.Contain(army));
            Assert.That(game.GameState, Is.EqualTo(GameState.GameOver), "No survivor turn may execute before conquest.");
            Assert.That(game.VictoryOutcome?.OutcomeKind, Is.EqualTo(VictoryOutcomeKind.Conquest));
            Assert.That(game.VictoryOutcome?.WinnerClanShortName, Is.EqualTo(survivor.Clan.ShortName));
            Assert.That(JsonConvert.SerializeObject(game.Snapshot().Players[1]), Is.EqualTo(rivalBefore));
            Assert.That(JsonConvert.SerializeObject(game.Snapshot().Random), Is.EqualTo(randomBefore));
        });

        var terminal = StableState();
        Assert.That(new StartTurnCommand(provider.GameController, survivor).Execute(), Is.EqualTo(ActionState.Failed));
        Assert.That(new EndTurnCommand(provider.GameController, survivor).Execute(), Is.EqualTo(ActionState.Failed));
        Assert.That(StableState(), Is.EqualTo(terminal));
    }

    [TestCase(true, TestName = "EndTurn_LastHumanRazesLastCity_NoHumansVisibleBeforeNextAiStarts")]
    [TestCase(false, TestName = "EndTurn_AiRazesLastCity_OtherSurvivorsDoNotBecomeFalseConquest")]
    public void LastCityRazed_WithTwoSurvivors_ExposesEliminationWithoutInventingWinner(bool human)
    {
        CreateCampaign(human, true);
        var game = Game.Current;
        var ending = game.GetCurrentPlayer();
        RazeOnlyCity();
        var survivorsBefore = JsonConvert.SerializeObject(game.Snapshot().Players.Skip(1).ToArray());
        var randomBefore = JsonConvert.SerializeObject(game.Snapshot().Random);

        Assert.That(new EndTurnCommand(provider.GameController, ending).Execute(), Is.EqualTo(ActionState.Succeeded));

        Assert.Multiple(() =>
        {
            Assert.That(ending.IsDead, Is.True);
            Assert.That(game.Players.Any(player => player.IsHuman && !player.IsDead), Is.EqualTo(!human),
                "The native ending processor must see the no-human decision before dispatching another AI turn.");
            Assert.That(game.GameState, Is.Not.EqualTo(GameState.GameOver), "Two surviving clans are not a conquest.");
            Assert.That(game.VictoryOutcome, Is.Null);
            Assert.That(JsonConvert.SerializeObject(game.Snapshot().Players.Skip(1).ToArray()), Is.EqualTo(survivorsBefore));
            Assert.That(JsonConvert.SerializeObject(game.Snapshot().Random), Is.EqualTo(randomBefore));
        });
    }

    [Test]
    public void EndTurn_RazesOneOfTwoCities_RemainsAliveAndAdvancesNormally()
    {
        CreateCampaign(true);
        var game = Game.Current;
        var ending = game.GetCurrentPlayer();
        var original = ending.GetCities().Single();
        var extra = World.Current.GetCities().Single(city => city.Clan.ShortName == "Neutral");
        foreach (var army in extra.MusterArmies().ToArray()) army.Player.TransferArmyTo(army, ending);
        ending.ClaimCity(extra);
        Assert.That(new RazeCityCommand(provider.CityController, original).Execute(), Is.EqualTo(ActionState.Succeeded));
        Assert.That(ending.GetCities(), Is.EquivalentTo(new[] { extra }));

        Assert.That(new EndTurnCommand(provider.GameController, ending).Execute(), Is.EqualTo(ActionState.Succeeded));

        Assert.That(ending.IsDead, Is.False);
        Assert.That(game.GetCurrentPlayer(), Is.SameAs(game.Players[1]));
        Assert.That(game.GameState, Is.EqualTo(GameState.StartingTurn));
        Assert.That(game.VictoryOutcome, Is.Null);
    }

    [TestCase(true, TestName = "EndTurn_AttackerTakesLastHumanCity_EliminatesVictimBeforeNextSeat")]
    [TestCase(false, TestName = "EndTurn_AttackerTakesLastAiCity_EliminatesVictimBeforeNextSeat")]
    public void AttackerTakesLastCity_ResolvesOtherCitylessClanAtAttackerEndTurn(bool victimHuman)
    {
        CreateCampaign(!victimHuman, true);
        var game = Game.Current;
        var attacker = game.GetCurrentPlayer();
        var victim = game.Players[1];
        var third = game.Players[2];
        var city = victim.GetCities().Single();
        Assert.That(victim.IsHuman, Is.EqualTo(victimHuman));
        Assert.That(city.MusterArmies(), Is.Empty, "This capture isolates elimination timing from battle rolls.");
        var infantry = ArmyInfo.GetArmyInfo("LightInfantry");
        var origin = World.Current.Map.Cast<Tile>().First(tile =>
            !tile.HasCity() && tile.GetAllArmies().Count == 0 &&
            city.GetTiles().Any(cityTile => tile.IsNeighbor(cityTile)) &&
            tile.CanTraverseHere(attacker.Clan, infantry));
        var capturer = attacker.ConscriptArmy(infantry, origin);
        Assert.That(new CaptureCityCommand(provider.CityController, attacker,
            new List<Army> { capturer }, city).Execute(), Is.EqualTo(ActionState.Succeeded));
        Assert.That(city.Player, Is.SameAs(attacker));
        Assert.That(victim.GetCities(), Is.Empty);
        Assert.That(victim.IsDead, Is.False, "Capture itself must not end the current turn.");
        var victimTurn = victim.Turn;
        var thirdBefore = JsonConvert.SerializeObject(game.Snapshot().Players[2]);
        var randomBefore = JsonConvert.SerializeObject(game.Snapshot().Random);

        Assert.That(new EndTurnCommand(provider.GameController, attacker).Execute(), Is.EqualTo(ActionState.Succeeded));

        Assert.Multiple(() =>
        {
            Assert.That(victim.IsDead, Is.True, "Do not wait for the victim's next StartTurn to discover the loss.");
            Assert.That(victim.Turn, Is.EqualTo(victimTurn), "The defeated clan takes no extra turn.");
            Assert.That(game.GetCurrentPlayer(), Is.SameAs(third), "Skip the newly eliminated seat.");
            Assert.That(attacker.IsDead, Is.False);
            Assert.That(third.IsDead, Is.False);
            Assert.That(game.GameState, Is.EqualTo(GameState.StartingTurn));
            Assert.That(game.VictoryOutcome, Is.Null, "Two survivors do not constitute conquest.");
            Assert.That(JsonConvert.SerializeObject(game.Snapshot().Players[2]), Is.EqualTo(thirdBefore));
            Assert.That(JsonConvert.SerializeObject(game.Snapshot().Random), Is.EqualTo(randomBefore));
        });
    }

    [Test]
    public void EndTurn_LastCityRazed_IgnoreGameOverPreservesSandboxClan()
    {
        CreateCampaign(true);
        var game = Game.Current;
        var ending = game.GetCurrentPlayer();
        var army = ending.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), ending.GetCities().Single().Tile);
        game.IgnoreGameOver = true;
        RazeOnlyCity();

        Assert.That(new EndTurnCommand(provider.GameController, ending).Execute(), Is.EqualTo(ActionState.Succeeded));

        Assert.That(ending.IsDead, Is.False);
        Assert.That(ending.GetArmies(), Does.Contain(army));
        Assert.That(game.GetCurrentPlayer(), Is.SameAs(game.Players[1]));
        Assert.That(game.GameState, Is.EqualTo(GameState.StartingTurn));
        Assert.That(game.VictoryOutcome, Is.Null);
    }

    private void CreateCampaign(bool endingHuman, bool thirdSeat = false)
    {
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        var settings = TestGameFactory.CreateDefaultNewGameSettings(TestUtilities.DefaultTestWorld);
        settings.Players[0].IsHuman = endingHuman;
        settings.Players[1].IsHuman = !endingHuman;
        if (thirdSeat)
        {
            settings.Players = settings.Players.Concat(new[]
            {
                new PlayerEntity { ClanShortName = "GreyDwarves", IsHuman = false }
            }).ToArray();
            settings.World.Cities.Single(city => city.ClanShortName == "Neutral").ClanShortName = "GreyDwarves";
        }
        GameFactory.Create(settings);
        provider = TestUtilities.CreateControllerProvider();
        Assert.That(Game.Current.GetCurrentPlayer().Clan.ShortName, Is.EqualTo("Sirians"));
        Assert.That(Game.Current.Players.All(player => !player.IsDead && player.GetCities().Count == 1), Is.True);
        Assert.That(Game.Current.IgnoreGameOver, Is.False);
        Assert.That(Game.Current.VictoryOutcome, Is.Null);
    }

    private void RazeOnlyCity()
    {
        var player = Game.Current.GetCurrentPlayer();
        Assert.That(new RazeCityCommand(provider.CityController, player.GetCities().Single()).Execute(), Is.EqualTo(ActionState.Succeeded));
        Assert.That(player.GetCities(), Is.Empty);
        Assert.That(player.IsDead, Is.False, "This fixture requires elimination at EndTurn, not during razing.");
    }

    private static string StableState()
    {
        var snapshot = Game.Current.Snapshot();
        snapshot.Timestamp = DateTime.MinValue;
        return JsonConvert.SerializeObject(snapshot);
    }
}
