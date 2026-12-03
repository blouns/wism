// Source-only draft: constructed reward, real native startup/search/pickup/end-turn.
// Install beside the existing NativeCityGarrisonJourneyTests partial fixture.
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Wism.Client.Commands.Heros;
using Wism.Client.Commands.Locations;
using Wism.Client.Commands.Players;
using Wism.Client.Core;
using Wism.Client.Core.Boons;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;

public sealed partial class ArmyUiInputTests
{
    [UnityTest]
    public IEnumerator ArtifactPickup_NativeSearchExhaustsHeroAndRetainedAiPicksUpBeforeSameTurnEnds()
    {
        var commands = manager.ControllerProvider.CommandController;
        yield return WaitFor(() => !commands.CommandExists(unity.LastCommandId + 1));
        Assert.That(Game.Current.GameState, Is.EqualTo(GameState.Ready));
        Assert.That(Game.Current.ArmiesSelected(), Is.False);
        Assert.That(Game.Current.Players.Count, Is.EqualTo(2));
        var human = Game.Current.GetCurrentPlayer();
        var ai = Game.Current.Players.Single(p => p != human);
        Assert.That(ai.Clan.ShortName, Is.EqualTo("LordBane"));
        Assert.That(ai.IsDead, Is.False);
        Assert.That(ai.GetArmies(), Is.Empty);
        Assert.That(human.GetArmies(), Is.EquivalentTo(new[] { hero }));
        var map = World.Current.Map;
        Assert.That(map.GetLength(0), Is.EqualTo(40));
        Assert.That(map.GetLength(1), Is.EqualTo(18));

        // Stage a safe field ruin; retain the scene's real controllers and provider.
        var remote = map[1, 1];
        Assert.That(remote.City == null && remote.Location == null, Is.True);
        Assert.That(remote.GetAllArmies(), Is.Empty);
        hero.Tile.RemoveArmies(new List<Army> { hero });
        remote.Terrain = MapBuilder.TerrainKinds["Road"];
        remote.AddArmy(hero);
        var originalCity = ai.GetCities().Single();
        var home = AddNativeGarrisonCity("NativePickupHome", 20, 14, ai);
        human.ClaimCity(originalCity);
        ai.Capitol = home;
        var tile = map[25, 9];
        Assert.That(tile.City == null && tile.Location == null, Is.True);
        Assert.That(tile.GetAllArmies(), Is.Empty);
        Assert.That(tile.HasItems(), Is.False);
        tile.Terrain = MapBuilder.TerrainKinds["Road"];
        var site = Location.Create(new Wism.Client.Modules.Infos.LocationInfo
        {
            ShortName = "NativePickupRuin", DisplayName = "Native Pickup Ruin",
            Kind = "Ruins", Terrain = "Road"
        });
        World.Current.AddLocation(site, tile);
        var info = ModFactory.FindArtifactInfo("StaffOfMight");
        Assert.That(info, Is.Not.Null);
        var artifact = Artifact.Create(info);
        var boon = new ArtifactBoon(artifact);
        site.Boon = boon;
        site.Monster = null;
        site.Searched = false;
        ai.IsHuman = false;
        ai.AiDifficulty = AiDifficultyTier.Lord;
        ai.Gold = 0; // Stage this hero for zero price; native startup recruitment remains enabled.
        var explorer = ai.HireHero(tile);
        Assert.That(explorer.Tile, Is.SameAs(tile));
        Assert.That(explorer.MovesRemaining, Is.GreaterThan(0));
        Assert.That(explorer.Items == null || !explorer.Items.Any(item => ReferenceEquals(item, artifact)), Is.True);
        Assert.That(tile.HasItems(), Is.False, "The actual search must release the artifact");

        var providerField = unity.GetType().GetField("adaptaProvider", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(providerField, Is.Not.Null);
        var provider = providerField.GetValue(unity);
        Assert.That(provider, Is.Not.Null);
        var entryTurn = ai.Turn;
        var firstId = commands.GetLastCommand().Id;
        var sawExhaustedGroundArtifact = false;
        var sawPickupBeforeEndTurn = false;
        unity.InteractiveUI = false;
        unity.ObserveAiMovement = false;
        unity.ShowAiCombat = false;
        manager.StandardTime = 0f;
        manager.WarTime = 0f;
        try
        {
            manager.EndTurn(); // Human end -> native AI startup -> regenerated AI batches -> AI end.
            var deadline = Time.realtimeSinceStartup + 60f;
            while (ai.Turn == entryTurn && Time.realtimeSinceStartup < deadline)
            {
                Assert.That(Game.Current.GameState, Is.Not.EqualTo(GameState.GameOver));
                Assert.That(explorer.IsDead, Is.False);
                Assert.That(commands.GetLastCommand().Id - firstId, Is.LessThan(256));
                if (Game.Current.GetCurrentPlayer() == ai && site.Searched && explorer.MovesRemaining == 0)
                {
                    sawExhaustedGroundArtifact |= tile.ContainsItem(artifact);
                    sawPickupBeforeEndTurn |= explorer.Items != null && explorer.Items.Contains(artifact);
                }
                yield return null;
            }
            Assert.That(ai.Turn, Is.EqualTo(entryTurn + 1), "Require the complete native AI turn");
            Assert.That(Game.Current.GetCurrentPlayer(), Is.SameAs(human));
            Assert.That(providerField.GetValue(unity), Is.SameAs(provider));
            var processedAll = commands.GetCommandsAfterId(firstId)
                .Where(c => c.Id <= unity.LastCommandId).ToArray();
            var processed = processedAll.Where(c => c.Player == ai).ToArray();
            CollectionAssert.AreEqual(new[] { "StartTurnCommand", "RecruitHeroCommand", "HireHeroCommand",
                "ReviewProductionCommand", "RenewProductionCommand" }, processed.Take(5).Select(c => c.GetType().Name));
            var start = processed.OfType<StartTurnCommand>().Single();
            var end = processed.OfType<EndTurnCommand>().Single();
            var search = processed.OfType<SearchRuinsCommand>().Single(c => c.Armies.Contains(explorer));
            Assert.That(start.Result, Is.EqualTo(Wism.Client.Controllers.ActionState.Succeeded));
            Assert.That(search.Result, Is.EqualTo(Wism.Client.Controllers.ActionState.Succeeded));
            Assert.That(search.Boon, Is.SameAs(boon));
            Assert.That(end.Result, Is.EqualTo(Wism.Client.Controllers.ActionState.Succeeded));
            TestContext.WriteLine("Frame observation: exhausted ground artifact=" + sawExhaustedGroundArtifact);
            Assert.That(site.Searched, Is.True);
            Assert.That(explorer.MovesRemaining, Is.EqualTo(explorer.Moves),
                "The completed native EndTurn performs normal movement replenishment");
            // TakeItemsCommand identifies its actor through Hero, not Command.Player.
            var pickups = processedAll.OfType<TakeItemsCommand>()
                .Where(c => ReferenceEquals(c.Hero, explorer)).ToArray();
            Assert.That(pickups, Has.Length.EqualTo(1), "Regenerated AI must perform exactly one pickup");
            Assert.That(pickups[0].Result, Is.EqualTo(Wism.Client.Controllers.ActionState.Succeeded));
            Assert.That(pickups[0].Id, Is.GreaterThan(search.Id).And.LessThan(end.Id));
            TestContext.WriteLine("Frame observation: pickup before end=" + sawPickupBeforeEndTurn);
            Assert.That(explorer.Items, Is.Not.Null);
            Assert.That(explorer.Items.Count(item => ReferenceEquals(item, artifact)), Is.EqualTo(1));
            Assert.That(tile.ContainsItem(artifact), Is.False);
            Assert.That(explorer.Tile, Is.SameAs(tile));
        }
        finally { unity.enabled = false; }
    }
}
