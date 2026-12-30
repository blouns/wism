using System;
using System.Linq;
using Newtonsoft.Json;
using NUnit.Framework;
using Wism.Client.Core;
using Wism.Client.Data.Entities;
using Wism.Client.Factories;
using Wism.Client.MapObjects;
using Wism.Client.Modules.Infos;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.Unit;

[TestFixture, NonParallelizable]
public sealed class InspectionAllegianceTests
{
    [SetUp]
    public void SetUp()
    {
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        GameFactory.Create(TestGameFactory.CreateDefaultNewGameSettings("TestWorld"));
    }

    [TestCase("GreyDwarves", false)]
    [TestCase("LordBane", false)]
    [TestCase("GreyDwarves", true)]
    [TestCase("LordBane", true)]
    public void Inspection_AdoptsNonNeutralArmiesAndPreservesNeutralSaveIdentity(string clan, bool terminalEntry)
    {
        var game = Game.Current;
        var winner = game.Players.SingleOrDefault(p => p.Clan.ShortName == clan);
        if (winner == null)
        {
            winner = Player.Create(Clan.Create(ClanInfo.GetClanInfo(clan)));
            game.Players.Add(winner);
        }
        var donor = game.Players.First(p => p != winner && p.Clan.ShortName != "Neutral");
        var soldier = donor.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), donor.GetCities().First().Tile);
        var hero = donor.HireHero(donor.GetCities().First().Tile);
        hero.DisplayName = "The retained hero";
        var flags = World.Current.Map.Cast<Tile>().Where(t => !t.HasCity() && !t.GetAllArmies().Any()).Take(4).ToArray();
        foreach (var tile in flags)
            tile.Terrain = Wism.Client.Modules.MapBuilder.TerrainKinds["Tower"];
        flags[0].TowerOwnerClanShortName = null;
        flags[1].TowerOwnerClanShortName = donor.Clan.ShortName;
        flags[2].TowerOwnerClanShortName = clan;
        flags[3].IsTowerRazed = true;
        flags[3].TowerOwnerClanShortName = null;
        var neutralCity = World.Current.GetCities().First(c => c.Clan.ShortName == "Neutral" && c.MusterArmies().Count > 0);
        var neutral = neutralCity.MusterArmies().First();
        var neutralOwner = neutral.Player;
        var neutralCityOwner = neutralCity.Player;
        var neutralRoster = neutralOwner.GetArmies().ToArray();
        var units = Board();
        var properties = units.Select(a => new { a.Id, a.ShortName, a.DisplayName, a.MovesRemaining, a.Moves, a.Strength, a.Tile }).ToArray();
        var turns = game.Players.Select(p => p.Turn).ToArray();
        var random = JsonConvert.SerializeObject(game.Snapshot().Random);
        var original = game.Snapshot();
        var originalBytes = JsonConvert.SerializeObject(original);
        var standings = new[] { new VictoryClanStanding(clan, winner.Clan.DisplayName, 50, 20, 500, true, false) }
            .Concat(Enumerable.Range(0, 7).Select(i => new VictoryClanStanding("rival" + i, "Rival", 4, 3, 40, false, false))).ToArray();
        var offer = VictoryEvaluator.EvaluateClassicSurrender(standings, 80, 40);
        Assert.That(offer.SurrenderEligible, Is.True);
        if (terminalEntry)
        {
            game.SetVictoryOutcome(offer.WithOutcome(VictoryOutcomeKind.DominanceVictory, false));
            game.Transition(GameState.GameOver);
            var outcome = game.VictoryOutcome;
            VictoryEvaluator.InspectRealm(game, World.Current);
            Assert.That(game.VictoryOutcome, Is.SameAs(outcome));
        }
        else
        {
            game.SetVictoryOutcome(offer);
            VictoryEvaluator.AcceptSurrender(game, World.Current, offer);
            Assert.That(game.VictoryOutcome.OutcomeKind, Is.EqualTo(VictoryOutcomeKind.InspectionMode));
        }
        Assert.That(flags.Take(3).All(t => t.TowerOwnerClanShortName == clan), Is.True);
        Assert.That(flags[3].TowerOwnerClanShortName, Is.Null);
        Assert.That(VictoryEvaluator.CompletedWinner(game).GetHeros(), Does.Contain(hero));
        Assert.That(soldier.Player, Is.SameAs(winner));
        Assert.That(hero.Player, Is.SameAs(winner));
        Assert.That(soldier.Clan, Is.SameAs(winner.Clan));
        Assert.That(winner.GetArmies().Count(a => ReferenceEquals(a, soldier)), Is.EqualTo(1));
        Assert.That(winner.GetHeros().Count(a => ReferenceEquals(a, hero)), Is.EqualTo(1));
        Assert.That(donor.GetArmies(), Is.Empty);
        Assert.That(neutral.Player, Is.SameAs(neutralOwner));
        Assert.That(neutralCity.Player, Is.SameAs(neutralCityOwner));
        Assert.That(neutralOwner.GetArmies(), Is.EqualTo(neutralRoster));
        Assert.That(Board(), Is.EqualTo(units));
        Assert.That(Board().Select(a => new { a.Id, a.ShortName, a.DisplayName, a.MovesRemaining, a.Moves, a.Strength, a.Tile }), Is.EqualTo(properties));
        Assert.That(game.Players.Select(p => p.Turn), Is.EqualTo(turns));
        Assert.That(JsonConvert.SerializeObject(game.Snapshot().Random), Is.EqualTo(random));
        Assert.That(JsonConvert.SerializeObject(original), Is.EqualTo(originalBytes), "Prior snapshots must remain untouched.");
        var identity = Board().Select(a => (a.Id, a.ShortName, a.Clan.ShortName)).ToArray();
        var stable = Stable();
        VictoryEvaluator.InspectRealm(game, World.Current);
        game.StartTurn(); game.EndTurn();
        Assert.That(Stable(), Is.EqualTo(stable));
        flags[0].TowerOwnerClanShortName = null;
        flags[1].TowerOwnerClanShortName = donor.Clan.ShortName;
        GameFactory.Load(JsonConvert.DeserializeObject<GameEntity>(JsonConvert.SerializeObject(game.Snapshot())));
        var restored = World.Current.Map.Cast<Tile>().Where(t => t.IsTower()).ToArray();
        Assert.That(restored.Length, Is.GreaterThanOrEqualTo(3));
        Assert.That(restored.All(t => t.TowerOwnerClanShortName == clan), Is.True);
        Assert.That(VictoryEvaluator.CompletedWinner(Game.Current).GetHeros().Select(h => h.Id), Does.Contain(hero.Id));
        Assert.That(Board().Select(a => (a.Id, a.ShortName, a.Clan.ShortName)), Is.EqualTo(identity));
        Assert.That(Game.Current.GameState, Is.EqualTo(GameState.GameOver));
        Assert.That(Game.Current.VictoryOutcome.WinnerClanShortName, Is.EqualTo(clan));
        Assert.That(JsonConvert.SerializeObject(Game.Current.Snapshot().Random), Is.EqualTo(random));
    }

    [Test]
    public void Inspection_WithoutTerminalWinnerDoesNotTransferAnything()
    {
        var before = Stable();
        VictoryEvaluator.InspectRealm(Game.Current, World.Current);
        Assert.That(Stable(), Is.EqualTo(before));
        Game.Current.Transition(GameState.GameOver);
        before = Stable();
        VictoryEvaluator.InspectRealm(Game.Current, World.Current);
        Assert.That(Stable(), Is.EqualTo(before));
    }

    private static Army[] Board() => World.Current.Map.Cast<Tile>().SelectMany(t => t.GetAllArmies()).OrderBy(a => a.Id).ToArray();
    private static string Stable()
    {
        var state = Game.Current.Snapshot(); state.Timestamp = DateTime.MinValue;
        return JsonConvert.SerializeObject(state);
    }
}
