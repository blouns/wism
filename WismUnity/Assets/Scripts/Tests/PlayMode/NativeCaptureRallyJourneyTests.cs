// Constructed native scenario, not an exact replay of Brian's human save.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Wism.Client.AI.Services;
using Wism.Client.Commands.Armies;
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
    public IEnumerator CaptureRally_SearchExhaustsHeroButEscortStillAttacksNearbyCityDuringNativeTurn()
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
        for (var x = 18; x <= 34; x++)
        for (var y = 6; y <= 15; y++)
        {
            Assert.That(map[x, y].City, Is.Null);
            Assert.That(map[x, y].Location, Is.Null);
            Assert.That(map[x, y].GetAllArmies(), Is.Empty);
            map[x, y].Terrain = MapBuilder.TerrainKinds["Road"];
        }
        var remote = map[1, 1];
        Assert.That(remote.City == null && remote.Location == null, Is.True);
        Assert.That(remote.GetAllArmies(), Is.Empty);
        hero.Tile.RemoveArmies(new List<Army> { hero });
        remote.Terrain = MapBuilder.TerrainKinds["Road"];
        remote.AddArmy(hero);

        var originalCity = ai.GetCities().Single();
        var home = AddNativeGarrisonCity("NativeCohesionHome", 20, 14, ai);
        human.ClaimCity(originalCity);
        ai.Capitol = home;
        // A defended target keeps immediate Capture utility below adjacent Rally.
        // An empty neutral would score >=10 once adjacent and would not reproduce the bug.
        var opportunity = AddNativeGarrisonCity("NativeCohesionOpportunity", 27, 9, human);
        opportunity.Defense = 0;
        foreach (var tile in opportunity.GetTiles())
        {
            var defender = human.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), tile);
            Assert.That(defender.Tile, Is.SameAs(tile));
            defender.Strength = 1;
        }
        map[26, 8].Terrain = map[26, 10].Terrain = MapBuilder.TerrainKinds["Water"];
        var site = Location.Create(new Wism.Client.Modules.Infos.LocationInfo
        {
            ShortName = "NativeCohesionRuin", DisplayName = "Native Cohesion Ruin",
            Kind = "Ruins", Terrain = "Road"
        });
        World.Current.AddLocation(site, map[25, 9]);
        site.Boon = new GoldBoon();
        site.Monster = null;
        site.Searched = false;
        typeof(Player).GetProperty(nameof(Player.Turn)).SetValue(ai, 1);
        ai.IsHuman = false;
        ai.AiDifficulty = AiDifficultyTier.Lord;
        ai.Gold = 0;
        var explorer = ai.HireHero(site.Tile);
        var escort = ai.ConscriptArmy(ArmyInfo.GetArmyInfo("Cavalry"), site.Tile);
        escort.Strength = Army.MaxStrength;
        Assert.That(explorer.Tile, Is.SameAs(site.Tile));
        Assert.That(escort.Tile, Is.SameAs(site.Tile));
        Assert.That(explorer.MovesRemaining, Is.GreaterThan(0));
        Assert.That(escort.Moves, Is.GreaterThan(8));
        Assert.That(opportunity.Player, Is.SameAs(human));
        Assert.That(opportunity.GetTiles().All(t => t.GetAllArmies().Count == 1), Is.True);
        Assert.That(new CombatEstimator().EstimateAttack(new List<Army> { escort }, opportunity.Tile).WinProbability,
            Is.GreaterThan(0.8), "The escort must have a viable assault, not a suicidal continuation");
        Assert.That(ai.GetCities(), Is.EquivalentTo(new[] { home }));

        var providerField = unity.GetType().GetField("adaptaProvider", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(providerField, Is.Not.Null);
        var provider = providerField.GetValue(unity);
        Assert.That(provider, Is.Not.Null);
        var entryTurn = ai.Turn;
        var firstId = commands.GetLastCommand().Id;
        var visited = new List<Tile> { escort.Tile };
        unity.InteractiveUI = false;
        unity.ObserveAiMovement = false;
        unity.ShowAiCombat = false;
        manager.StandardTime = 0f;
        manager.WarTime = 0f;
        try
        {
            manager.EndTurn();
            var deadline = Time.realtimeSinceStartup + 90f;
            while (ai.Turn == entryTurn && Time.realtimeSinceStartup < deadline)
            {
                Assert.That(Game.Current.GameState, Is.Not.EqualTo(GameState.GameOver));
                Assert.That(commands.GetLastCommand().Id - firstId, Is.LessThan(2048));
                Assert.That(escort.IsDead || explorer.IsDead, Is.False);
                if (visited[visited.Count - 1] != escort.Tile) visited.Add(escort.Tile);
                yield return null;
            }
            Assert.That(ai.Turn, Is.EqualTo(entryTurn + 1));
            Assert.That(Game.Current.GetCurrentPlayer(), Is.SameAs(human));
            Assert.That(providerField.GetValue(unity), Is.SameAs(provider));
            var processed = commands.GetCommandsAfterId(firstId)
                .Where(c => c.Player == ai && c.Id <= unity.LastCommandId).ToArray();
            Assert.That(processed.Take(5).Select(c => c.GetType().Name), Is.EqualTo(new[] {
                "StartTurnCommand", "RecruitHeroCommand", "HireHeroCommand",
                "ReviewProductionCommand", "RenewProductionCommand" }));
            Assert.That(processed.OfType<StartTurnCommand>().Single().Result,
                Is.EqualTo(Wism.Client.Controllers.ActionState.Succeeded));
            Assert.That(processed.OfType<EndTurnCommand>().Single().Result,
                Is.EqualTo(Wism.Client.Controllers.ActionState.Succeeded));
            var search = processed.OfType<SearchRuinsCommand>().Single(c => c.Armies.Contains(explorer));
            Assert.That(search.Result, Is.EqualTo(Wism.Client.Controllers.ActionState.Succeeded));
            var firstMove = processed.OfType<MoveOnceCommand>()
                .First(c => c.Armies.Contains(escort) && c.Result == Wism.Client.Controllers.ActionState.Succeeded);
            Assert.That(firstMove.Id, Is.GreaterThan(search.Id));
            Assert.That(site.Searched, Is.True, "The intended native exhaustion setup must actually occur");
            Assert.That(explorer.MovesRemaining, Is.EqualTo(explorer.Moves),
                "Real EndTurn replenishes movement; successful Search establishes the prior exhaustion");
            Assert.That(processed.OfType<MoveOnceCommand>().Any(c => c.Armies.Contains(explorer)), Is.False,
                "The searched-out hero must not travel during this AI turn");
            Assert.That(explorer.Tile, Is.SameAs(site.Tile));
            // Frame observations are diagnostics, not a complete command-level movement trace.
            Debug.Log("[CaptureRallyFixture] Escort observed tiles: " +
                string.Join(" -> ", visited.Select(t => $"{t.X},{t.Y}")));
            Assert.That(opportunity.Player, Is.SameAs(ai),
                "A viable ordinary escort must assault/capture while the searched-out hero rests");
            Assert.That(processed.OfType<AttackOnceCommand>().Any(c =>
                c.OriginalAttackingArmies.Contains(escort) &&
                opportunity.GetTiles().Any(t => t.X == c.X && t.Y == c.Y) &&
                c.Result == Wism.Client.Controllers.ActionState.Succeeded), Is.True,
                "Ownership must follow a real successful assault, not a parked army or fixture edit");
        }
        finally { unity.enabled = false; }
    }
}
