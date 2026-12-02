using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Wism.Client.Commands.Players;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;

public sealed partial class ArmyUiInputTests
{
    [UnityTest]
    public IEnumerator CityGarrison_EstablishedRealmRetainsResidentThroughNativeTurnAndExpands()
    {
        var commands = manager.ControllerProvider.CommandController;
        yield return WaitFor(() => !commands.CommandExists(unity.LastCommandId + 1));
        Assert.That(Game.Current.GameState, Is.EqualTo(GameState.Ready));
        Assert.That(Game.Current.ArmiesSelected(), Is.False);
        Assert.That(Game.Current.Players.Count, Is.EqualTo(2));
        var human = Game.Current.GetCurrentPlayer();
        var ai = Game.Current.Players.Single(p => p != human);
        Assert.That(human.Clan.ShortName, Is.EqualTo("Sirians"));
        Assert.That(ai.Clan.ShortName, Is.EqualTo("LordBane"));
        Assert.That(ai.IsDead, Is.False);
        Assert.That(ai.GetArmies(), Is.Empty, "Fixture must precede Bane's first native startup");
        Assert.That(human.GetArmies(), Has.Count.EqualTo(1));
        Assert.That(human.GetArmies().Single(), Is.SameAs(hero));

        var map = World.Current.Map;
        // Native TestWorld is built from its scene tilemap, not mod/Worlds/TestWorld/Map.json.
        Assert.That(map.GetLength(0), Is.EqualTo(40));
        Assert.That(map.GetLength(1), Is.EqualTo(18));
        // Keep the scene/world dimensions and Unity-created controllers/provider.
        // Stage a clear road patch with nonoverlapping 2x2 cities in the east.
        for (var x = 18; x <= 34; x++)
        for (var y = 6; y <= 15; y++)
        {
            var tile = map[x, y];
            Assert.That(tile.City, Is.Null);
            Assert.That(tile.Location, Is.Null);
            Assert.That(tile.GetAllArmies(), Is.Empty);
            tile.Terrain = MapBuilder.TerrainKinds["Road"];
        }
        // Keep the only hostile army beyond two renewed movement budgets so a
        // threat-based reserve cannot accidentally make the routine-garrison control pass.
        var remote = map[1, 1];
        Assert.That(remote.City == null && remote.Location == null, Is.True);
        Assert.That(remote.GetAllArmies(), Is.Empty);
        Assert.That(hero.Tile.Armies, Does.Contain(hero));
        hero.Tile.RemoveArmies(new List<Army> { hero });
        remote.Terrain = MapBuilder.TerrainKinds["Road"];
        remote.AddArmy(hero);

        var originalCities = ai.GetCities().ToArray();
        Assert.That(originalCities.Length, Is.EqualTo(1));
        Assert.That(originalCities[0].ShortName, Is.EqualTo("BanesCitadel"));
        var home = AddNativeGarrisonCity("NativeReserveHome", 20, 14, ai);
        var garrison = AddNativeGarrisonCity("NativeReserveCity", 33, 9, ai);
        AddNativeGarrisonCity("NativeReserveOwnedOne", 24, 14, ai);
        AddNativeGarrisonCity("NativeReserveOwnedTwo", 28, 14, ai);
        human.ClaimCity(originalCities[0]);
        ai.Capitol = home;
        var neutral = Player.GetNeutralPlayer();
        var opportunity = AddNativeGarrisonCity("NativeReserveOpportunity", 28, 9, neutral);
        typeof(Player).GetProperty(nameof(Player.Turn)).SetValue(ai, 12);
        ai.Gold = 1000;
        ai.IsHuman = false;
        ai.AiDifficulty = AiDifficultyTier.Lord;
        var residents = Enumerable.Range(0, 3)
            .Select(_ => ai.ConscriptArmy(ArmyInfo.GetArmyInfo("HeavyInfantry"), garrison.Tile)).ToList();
        var cavalry = ai.ConscriptArmy(ArmyInfo.GetArmyInfo("Cavalry"), garrison.Tile);
        residents.Add(cavalry);
        var residentIds = new HashSet<int>(residents.Select(a => a.Id));

        Assert.That(ai.GetCities(), Has.Count.EqualTo(4));
        Assert.That(ai.Turn, Is.EqualTo(12));
        Assert.That(garrison, Is.Not.SameAs(ai.Capitol));
        Assert.That(ai.GetCities().All(c => c.Player == ai), Is.True);
        Assert.That(garrison.GetTiles().SelectMany(t => t.GetAllArmies()), Is.EquivalentTo(residents));
        Assert.That(residents.All(a => !(a is Hero) && !a.IsSpecial() && a.MovesRemaining > 0), Is.True);
        Assert.That(opportunity.Player, Is.SameAs(neutral));
        Assert.That(opportunity.GetTiles().SelectMany(t => t.GetAllArmies()), Is.Empty);
        Assert.That(Math.Max(Math.Abs(hero.X - garrison.X), Math.Abs(hero.Y - garrison.Y)),
            Is.GreaterThan(hero.Moves * 2), "Control must not substitute threat retention for routine defense");
        Assert.That(cavalry.MovesRemaining, Is.GreaterThan(5), "Nearby neutral must be reachable this turn");

        // Observe the existing native provider; never generate or execute commands ourselves.
        var providerField = unity.GetType().GetField("adaptaProvider", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(providerField, Is.Not.Null);
        var provider = providerField.GetValue(unity);
        Assert.That(provider, Is.Not.Null);
        var entryTurn = ai.Turn;
        var firstId = commands.GetLastCommand().Id;
        unity.InteractiveUI = false; // Automatic human acknowledgments; native AI processors remain active.
        unity.ObserveAiMovement = false;
        unity.ShowAiCombat = false;
        manager.StandardTime = 0f;
        manager.WarTime = 0f;
        try
        {
            manager.EndTurn(); // Human end -> native startup queue -> repeated native AI batches -> AI end.
            var deadline = Time.realtimeSinceStartup + 90f;
            while (ai.Turn == entryTurn && Time.realtimeSinceStartup < deadline)
            {
                Assert.That(Game.Current.GameState, Is.Not.EqualTo(GameState.GameOver));
                Assert.That(commands.GetLastCommand().Id - firstId, Is.LessThan(2048), "Native command loop did not converge");
                yield return null;
            }
            Assert.That(ai.Turn, Is.EqualTo(entryTurn + 1), "Must complete a native turn, not merely one decision batch");
            Assert.That(Game.Current.GetCurrentPlayer(), Is.SameAs(human));
            Assert.That(Game.Current.GameState, Is.Not.EqualTo(GameState.GameOver));
            Assert.That(providerField.GetValue(unity), Is.SameAs(provider));

            var processed = commands.GetCommandsAfterId(firstId)
                .Where(c => c.Player == ai && c.Id <= unity.LastCommandId).ToArray();
            CollectionAssert.AreEqual(new[] { "StartTurnCommand", "RecruitHeroCommand", "HireHeroCommand",
                    "ReviewProductionCommand", "RenewProductionCommand" },
                processed.Take(5).Select(c => c.GetType().Name));
            Assert.That(processed.OfType<StartTurnCommand>().Single().Result,
                Is.EqualTo(Wism.Client.Controllers.ActionState.Succeeded));
            Assert.That(processed.OfType<EndTurnCommand>().Single().Result,
                Is.EqualTo(Wism.Client.Controllers.ActionState.Succeeded));
            // Native Renew/Hire may intentionally skip core Execute. Their processed IDs,
            // actual turn transition and resulting world state are used, not default Results.
            Assert.That(garrison.GetTiles().SelectMany(t => t.GetAllArmies())
                .Count(a => a.Player == ai && !a.IsDead && residentIds.Contains(a.Id)), Is.GreaterThanOrEqualTo(1),
                "An original ordinary resident must still be at home after the complete native turn");
            Assert.That(residents.Any(a => !a.IsDead && a.Tile.City != garrison), Is.True,
                "Parking the entire original force is not acceptable defense");
            Assert.That(opportunity.Player, Is.SameAs(ai), "Light defense must still permit the nearby capture");
        }
        finally
        {
            // The shared fixture teardown unloads TestWorld; stop native updates first.
            unity.enabled = false;
        }
    }

    private static City AddNativeGarrisonCity(string name, int x, int y, Player owner)
    {
        var map = World.Current.Map;
        foreach (var tile in new[] { map[x, y], map[x + 1, y], map[x, y - 1], map[x + 1, y - 1] })
        {
            Assert.That(tile.City == null && tile.Location == null, Is.True, "Constructed city footprint overlap");
            Assert.That(tile.GetAllArmies(), Is.Empty);
        }
        var city = City.Create(new CityInfo
        {
            ShortName = name, DisplayName = name, Income = 20,
            ProductionInfos = Array.Empty<ProductionInfo>()
        });
        World.Current.AddCity(city, map[x, y]);
        owner.ClaimCity(city);
        Assert.That(owner.GetCities(), Does.Contain(city));
        return city;
    }
}


