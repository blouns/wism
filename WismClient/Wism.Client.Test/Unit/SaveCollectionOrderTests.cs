using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Wism.Client.Core;
using Wism.Client.Data;
using Wism.Client.Data.Entities;
using Wism.Client.Factories;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.Unit;

[TestFixture]
[NonParallelizable]
public class SaveCollectionOrderTests
{
    private static readonly JsonSerializerSettings Settings = new() { ContractResolver = new JsonContractResolver() };

    [SetUp]
    public void Setup()
    {
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        Game.CreateDefaultGame(TestUtilities.DefaultTestWorld);
        var world = World.Current;
        // The default map is 6x6; define our cities explicitly instead of
        // depending on which city templates the selected world contains.
        var first = CreateCity("Marthos");
        var second = CreateCity("BanesCitadel");
        var third = CreateCity("Deserton");
        world.AddCity(first, world.Map[1, 1]);
        world.AddCity(second, world.Map[4, 4]);
        world.AddCity(third, world.Map[0, 4]);
        var player = Game.Current.Players[0];
        player.ClaimCity(first);
        player.ClaimCity(third);
        player.ClaimCity(second);
    }

    [Test]
    public void Load_PreservesCaptureOrderAndReplacementCapital()
    {
        var before = Snapshot();
        Assert.That(before.Players[0].MyCitiesShortNames, Is.EqualTo(new[] { "Marthos", "Deserton", "BanesCitadel" }));
        GameFactory.Load(before);
        AssertStateEqual(before, Game.Current.Snapshot());
        Game.Current.Players[1].ClaimCity(World.Current.FindCity("Marthos"));
        Assert.That(Game.Current.Players[0].Capitol.ShortName, Is.EqualTo("Deserton"));
        Assert.That(Game.Current.Players[0].GetCities().Select(c => c.ShortName),
            Is.EqualTo(new[] { "Deserton", "BanesCitadel" }));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Load_PreservesTileAndSelectionOrderAcrossRepeatedRoundTrips(bool selected)
    {
        var armies = AddStack();
        if (selected) Game.Current.SelectArmies(armies);
        else armies[0].Tile.Armies.Reverse();
        var before = Snapshot();
        var tile = before.World.Tiles.Single(t => t.X == 2 && t.Y == 2);
        Assert.That(selected ? tile.VisitingArmyIds : tile.ArmyIds, Is.EqualTo(armies.Select(a => a.Id).Reverse()));
        for (var repetition = 0; repetition < 2; repetition++)
        {
            GameFactory.Load(before);
            AssertStateEqual(before, Game.Current.Snapshot());
            var loadedTile = World.Current.Map[2, 2];
            var loaded = selected ? loadedTile.VisitingArmies : loadedTile.Armies;
            Assert.That(loaded.Select(a => a.Id), Is.EqualTo(armies.Select(a => a.Id).Reverse()));
            Assert.That(loaded.All(a => a.Tile == loadedTile && Game.Current.Players[0].GetArmies().Contains(a)), Is.True);
            if (selected)
                Assert.That(Game.Current.GetSelectedArmies(), Is.EqualTo(loaded));
        }
    }

    [Test]
    public void Load_AbsentCityOrderKeepsOwnershipInReconstructedOrder()
    {
        var snapshot = Snapshot();
        snapshot.Players[0].MyCitiesShortNames = null;
        GameFactory.Load(snapshot);
        Assert.That(Game.Current.Players[0].GetCities().Select(c => c.ShortName),
            Is.EqualTo(new[] { "Marthos", "BanesCitadel", "Deserton" }));
        Assert.That(Game.Current.Players[0].Capitol.ShortName, Is.EqualTo("Marthos"));
    }

    [Test]
    public void Load_AbsentTileListsRemainEmpty()
    {
        var snapshot = Snapshot();
        foreach (var tile in snapshot.World.Tiles)
        {
            tile.ArmyIds = null;
            tile.VisitingArmyIds = null;
        }
        GameFactory.Load(snapshot);
        Assert.That(Game.Current.GetAllArmies(), Is.Empty);
        Assert.That(World.Current.Map.Cast<Tile>().All(t => !t.HasAnyArmies()), Is.True);
    }

    [Test]
    public void Load_AbsentSelectionDoesNotInventSelectedUnits()
    {
        Game.Current.SelectArmies(AddStack());
        var snapshot = Snapshot();
        var visiting = snapshot.World.Tiles.Single(t => t.X == 2 && t.Y == 2).VisitingArmyIds;
        snapshot.SelectedArmyIds = null;
        GameFactory.Load(snapshot);
        Assert.That(Game.Current.GetSelectedArmies(), Is.Null);
        Assert.That(World.Current.Map[2, 2].VisitingArmies.Select(a => a.Id), Is.EqualTo(visiting));
    }

    [TestCase("city-missing")]
    [TestCase("city-duplicate")]
    [TestCase("city-foreign-owner")]
    [TestCase("tile-missing")]
    [TestCase("tile-duplicate")]
    [TestCase("tile-double-membership")]
    [TestCase("tile-two-positions")]
    [TestCase("selected-missing")]
    [TestCase("selected-duplicate")]
    [TestCase("selected-foreign-owner")]
    public void Load_InvalidOrderingReferencesRollBackWithoutChangingLiveState(string corruption)
    {
        AddStack();
        var enemy = Game.Current.Players[1].ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), World.Current.Map[3, 2]);
        var game = Game.Current;
        var world = World.Current;
        var lastId = ArmyFactory.LastId;
        var before = Snapshot();
        var broken = Snapshot();
        var tile = broken.World.Tiles.Single(t => t.X == 2 && t.Y == 2);
        switch (corruption)
        {
            case "city-missing": broken.Players[0].MyCitiesShortNames[1] = "MissingCity"; break;
            case "city-duplicate": broken.Players[0].MyCitiesShortNames[1] = broken.Players[0].MyCitiesShortNames[0]; break;
            case "city-foreign-owner": broken.Players[1].MyCitiesShortNames = new[] { "Marthos" }; broken.Players[0].MyCitiesShortNames = null; break;
            case "tile-missing": tile.ArmyIds[0] = int.MaxValue; break;
            case "tile-duplicate": tile.ArmyIds[1] = tile.ArmyIds[0]; break;
            case "tile-double-membership": tile.VisitingArmyIds = new[] { tile.ArmyIds[0] }; break;
            case "tile-two-positions": broken.World.Tiles.Single(t => t.X == 2 && t.Y == 3).ArmyIds = new[] { tile.ArmyIds[0] }; break;
            case "selected-missing": broken.SelectedArmyIds = new[] { int.MaxValue }; break;
            case "selected-duplicate": broken.SelectedArmyIds = new[] { tile.ArmyIds[0], tile.ArmyIds[0] }; break;
            case "selected-foreign-owner": broken.SelectedArmyIds = new[] { enemy.Id }; break;
        }

        Assert.Catch(() => GameFactory.Load(broken));
        Assert.Multiple(() =>
        {
            Assert.That(Game.Current, Is.SameAs(game));
            Assert.That(World.Current, Is.SameAs(world));
            Assert.That(ArmyFactory.LastId, Is.EqualTo(lastId));
        });
        AssertStateEqual(before, game.Snapshot());
        GameFactory.Load(before);
        AssertStateEqual(before, Game.Current.Snapshot());
    }

    private static List<Army> AddStack()
    {
        var player = Game.Current.Players[0];
        var tile = World.Current.Map[2, 2];
        return new List<Army>
        {
            player.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), tile),
            player.ConscriptArmy(ModFactory.FindArmyInfo("Cavalry"), tile)
        };
    }

    private static City CreateCity(string name) => City.Create(new CityInfo
    {
        ShortName = name, DisplayName = name, Defense = 3, Income = 20,
        ProductionInfos = new[]
        {
            new ProductionInfo
            {
                ArmyInfoName = "LightInfantry", TurnsToProduce = 1,
                Upkeep = 4, Moves = 12, Strength = 3
            }
        }
    });

    private static GameEntity Snapshot() => JsonConvert.DeserializeObject<GameEntity>(
        JsonConvert.SerializeObject(Game.Current.Snapshot(), Settings), Settings);

    private static void AssertStateEqual(GameEntity expected, GameEntity actual)
    {
        var first = JObject.Parse(JsonConvert.SerializeObject(expected, Settings));
        var second = JObject.Parse(JsonConvert.SerializeObject(actual, Settings));
        first.Remove("Timestamp"); second.Remove("Timestamp");
        Assert.That(JToken.DeepEquals(first, second), Is.True, "Full snapshot, including collection order, must survive loading.");
    }
}
