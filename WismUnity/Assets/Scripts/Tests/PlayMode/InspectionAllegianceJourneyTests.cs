using System.Collections;
using System.Linq;
using Assets.Scripts.Managers;
using Assets.Scripts.UI;
using Assets.Tests.PlayMode;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Wism.Client.Core;
using Wism.Client.Modules.Infos;

public sealed partial class ArmyUiInputTests
{
    [UnityTest] public IEnumerator InspectionAllegiance_GreyDwarvesOwnUnitsAndNeutralExclusion() => InspectionAllegiance("GreyDwarves");
    [UnityTest] public IEnumerator InspectionAllegiance_LordBaneOwnUnitsAndNeutralExclusion() => InspectionAllegiance("LordBane");

    private IEnumerator InspectionAllegiance(string clan)
    {
        yield return new WaitForLastCommand(manager.ControllerProvider);
        var game = Game.Current;
        var winner = game.Players.SingleOrDefault(p => p.Clan.ShortName == clan);
        if (winner == null)
        {
            winner = Player.Create(Clan.Create(ClanInfo.GetClanInfo(clan)));
            winner.IsHuman = true;
            game.Players.Add(winner);
        }
        var donor = hero.Player;
        Assert.That(donor, Is.Not.SameAs(winner));
        var neutralCity = World.Current.GetCities().First(c => c.Clan.ShortName == "Neutral" && c.MusterArmies().Count > 0);
        var neutral = neutralCity.MusterArmies().First();
        var neutralOwner = neutral.Player;
        var neutralCityOwner = neutralCity.Player;
        var neutralId = neutral.Id;
        var allIds = World.Current.Map.Cast<Tile>().SelectMany(t => t.GetAllArmies()).Select(a => a.Id).OrderBy(id => id).ToArray();
        var armyManager = Object.FindAnyObjectByType<ArmyManager>();
        var cityManager = Object.FindAnyObjectByType<CityManager>();
        cityManager.DrawCities();
        var tilemap = armyManager.WorldTilemap.GetComponent<UnityEngine.Tilemaps.Tilemap>();
        var neutralCell = tilemap.WorldToCell(armyManager.WorldTilemap.ConvertGameToUnityVector(neutralCity.X, neutralCity.Y));
        var neutralVisual = tilemap.GetTile(neutralCell);
        Assert.That(neutralVisual.name.ToLowerInvariant(), Does.Contain("neutral"));
        armyManager.DrawArmyGameObjects();
        var oldObject = armyManager.ArmyDictionary[hero.Id].GameObject;
        var oldName = hero.DisplayName;
        var standings = new[] { new VictoryClanStanding(clan, winner.Clan.DisplayName, 50, 20, 500, true, false) }
            .Concat(Enumerable.Range(0, 7).Select(i => new VictoryClanStanding("rival" + i, "Rival", 4, 3, 40, false, false))).ToArray();
        game.SetVictoryOutcome(VictoryEvaluator.EvaluateClassicSurrender(standings, 80, winner.Turn));
        unity.InteractiveUI = true;
        yield return OpenSurrenderChoice();
        yield return PressJourneyButton(CampaignButton("AcceptSurrender"));
        yield return WaitFor(() => unity.CampaignPresentation.Page == CampaignPage.Victory);
        yield return PressJourneyButton(CampaignButton("CampaignContinue"));
        yield return PressJourneyButton(CampaignButton("CampaignContinue"));
        Assert.That(unity.CampaignPresentation.Page, Is.EqualTo(CampaignPage.Inspection));
        yield return PressJourneyButton(CampaignButton("CampaignContinue"));
        armyManager.DrawArmyGameObjects();
        var shown = armyManager.ArmyDictionary[hero.Id];
        Assert.That(shown.GameObject, Is.Not.SameAs(oldObject));
        Assert.That(oldObject == null || !oldObject.activeSelf, Is.True);
        Assert.That(shown.Army, Is.SameAs(hero));
        Assert.That(hero.Player, Is.SameAs(winner));
        Assert.That(hero.Clan, Is.SameAs(winner.Clan));
        Assert.That(hero.DisplayName, Is.EqualTo(oldName));
        Assert.That(winner.GetArmies().Count(a => ReferenceEquals(a, hero)), Is.EqualTo(1));
        Assert.That(donor.GetArmies(), Is.Empty);
        Assert.That(shown.RenderedClanShortName, Is.EqualTo(clan));
        Assert.That(shown.GameObject.GetComponent<SpriteRenderer>().sprite,
            Is.EqualTo(armyManager.FindGameObjectKind(hero).GetComponent<SpriteRenderer>().sprite));
        var flags = armyManager.GetComponent<FlagManager>();
        var expectedFlag = flags.FindGameObjectKind(winner.Clan, hero.Tile.GetAllArmies().Count);
        Assert.That(shown.GameObject.GetComponentInChildren<ArmyFlagSize>(true).GetComponent<SpriteRenderer>().sprite,
            Is.EqualTo(expectedFlag.GetComponent<SpriteRenderer>().sprite));
        Assert.That(neutral.Player, Is.SameAs(neutralOwner));
        Assert.That(neutral.Clan.ShortName, Is.EqualTo("Neutral"));
        Assert.That(neutralCity.Player, Is.SameAs(neutralCityOwner));
        Assert.That(neutral.Id, Is.EqualTo(neutralId));
        cityManager.DrawCities();
        Assert.That(tilemap.GetTile(neutralCell), Is.SameAs(neutralVisual), "Neutral garrison/city presentation must not adopt the winner's banner.");
        Assert.That(World.Current.Map.Cast<Tile>().SelectMany(t => t.GetAllArmies()).Select(a => a.Id).OrderBy(id => id), Is.EqualTo(allIds));
        var terminal = TerminalState();
        var lastCommand = unity.LastCommandId;
        for (int i = 0; i < 10; i++) yield return new WaitForFixedUpdate();
        Assert.That(TerminalState(), Is.EqualTo(terminal));
        Assert.That(unity.LastCommandId, Is.EqualTo(lastCommand));
        Assert.That(game.VictoryOutcome.WinnerClanShortName, Is.EqualTo(clan));
        Assert.That(game.GameState, Is.EqualTo(GameState.GameOver));
    }
}
