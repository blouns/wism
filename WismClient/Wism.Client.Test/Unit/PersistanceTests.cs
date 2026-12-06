using System;
using System.Collections.Generic;
using NUnit.Framework;
using Wism.Client.Core;
using Wism.Client.Core.Boons;
using Wism.Client.Data;
using Wism.Client.Data.Entities;
using Wism.Client.Factories;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.Unit;

[TestFixture]
public class PersistanceTests
{
    [OneTimeSetUp]
    public void OneTimeSetup()
    {
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
    }

    [SetUp]
    public void Setup()
    {
        Game.CreateDefaultGame(TestUtilities.DefaultTestWorld);
    }

    [Test]
    public void Snapshot_DefaultWorld_Success()
    {
        // Assemble

        // Act
        var gameSnapshot = Game.Current.Snapshot();

        // Assert

        // Basic properties
        Assert.That(gameSnapshot, Is.Not.Null);
        Assert.That(gameSnapshot.CurrentPlayerIndex, Is.EqualTo(0));
        Assert.That(gameSnapshot.GameState, Is.EqualTo(GameState.Ready));
        Assert.That(gameSnapshot.LastArmyId, Is.EqualTo(0));

        // Random
        Assert.That(gameSnapshot.Random, Is.Not.Null);
        Assert.That(gameSnapshot.Random.Seed, Is.EqualTo(Game.DefaultRandomSeed));
        Assert.That(gameSnapshot.Random.SeedArray, Has.Length.EqualTo(56));

        // War Strategy
        Assert.That(gameSnapshot.WarStrategy, Is.Not.Null);
        Assert.That(string.IsNullOrWhiteSpace(gameSnapshot.WarStrategy.AssemblyName), Is.False);
        Assert.That(string.IsNullOrWhiteSpace(gameSnapshot.WarStrategy.TypeName), Is.False);

        // Players
        Assert.That(gameSnapshot.Players, Is.Not.Null);
        Assert.That(gameSnapshot.Players.Length, Is.EqualTo(Game.Current.Players.Count));

        // World
        Assert.That(gameSnapshot.World, Is.Not.Null);
        Assert.That(gameSnapshot.World.Cities, Is.Null);
        Assert.That(gameSnapshot.World.Locations, Is.Null);
        Assert.That(gameSnapshot.World.MapXUpperBound, Is.EqualTo(World.Current.Map.GetUpperBound(0) + 1));
        Assert.That(gameSnapshot.World.MapYUpperBound, Is.EqualTo(World.Current.Map.GetUpperBound(1) + 1));
        Assert.That(gameSnapshot.World.Name, Is.EqualTo(World.Current.Name));

        // Tiles
        Assert.That(gameSnapshot.World.Tiles, Is.Not.Null);
        EntityValidator.ValidateTiles(World.Current, gameSnapshot.World.Tiles,
            gameSnapshot.World.MapXUpperBound, gameSnapshot.World.MapYUpperBound);
    }

    [Test]
    public void SnapshotAndLoad_PreservesAiDifficulty()
    {
        var player = Game.Current.Players[0];
        player.IsHuman = false;
        player.AiDifficulty = AiDifficultyTier.Warlord;

        var snapshot = Game.Current.Snapshot();

        Assert.That(snapshot.Players[0].AiDifficulty, Is.EqualTo(AiDifficultyTier.Warlord));
        GameFactory.Load(snapshot);
        Assert.That(Game.Current.Players[0].AiDifficulty, Is.EqualTo(AiDifficultyTier.Warlord));
    }

    [Test]
    public void CreatePlayer_LegacyAiWithoutDifficultyDefaultsToLord()
    {
        var player = PlayerFactory.Create(new PlayerEntity
        {
            ClanShortName = "Sirians",
            IsHuman = false
        });

        Assert.That(player.AiDifficulty, Is.EqualTo(AiDifficultyTier.Lord));
    }

    [Test]
    public void Snapshot_DefaultWorldOnePlayerWithArmies_Success()
    {
        // Assemble
        var player1 = Game.Current.Players[0];
        var tile = World.Current.Map[2, 2];
        player1.HireHero(tile);
        player1.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), tile);

        // Act
        var gameSnapshot = Game.Current.Snapshot();

        // Assert
        Assert.That(gameSnapshot, Is.Not.Null);
        Assert.That(gameSnapshot.LastArmyId, Is.EqualTo(2));
        Assert.That(gameSnapshot.World, Is.Not.Null);

        // Tiles
        Assert.That(gameSnapshot.World.Tiles, Is.Not.Null);
        EntityValidator.ValidateTiles(World.Current, gameSnapshot.World.Tiles,
            gameSnapshot.World.MapXUpperBound, gameSnapshot.World.MapYUpperBound);
    }

    [Test]
    public void Snapshot_DefaultWorldTwoPlayersWithArmies_Success()
    {
        // Assemble
        var player1 = Game.Current.Players[0];
        var tile = World.Current.Map[2, 2];
        player1.HireHero(tile);
        player1.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), tile);

        var player2 = Game.Current.Players[1];
        tile = World.Current.Map[3, 3];
        player2.HireHero(tile);
        player2.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), tile);

        // Act
        var gameSnapshot = Game.Current.Snapshot();

        // Assert
        Assert.That(gameSnapshot, Is.Not.Null);
        Assert.That(gameSnapshot.LastArmyId, Is.EqualTo(4));
        Assert.That(gameSnapshot.Players.Length, Is.EqualTo(Game.Current.Players.Count));
        Assert.That(gameSnapshot.World, Is.Not.Null);

        // Tiles
        Assert.That(gameSnapshot.World.Tiles, Is.Not.Null);
        EntityValidator.ValidateTiles(World.Current, gameSnapshot.World.Tiles,
            gameSnapshot.World.MapXUpperBound, gameSnapshot.World.MapYUpperBound);
    }

    [Test]
    public void Snapshot_DefaultWorldWithCities_Success()
    {
        // Assemble
        var tile1 = World.Current.Map[1, 1];
        var city1 = MapBuilder.FindCity("Marthos");
        World.Current.AddCity(city1, tile1);

        var tile2 = World.Current.Map[3, 3];
        var city2 = MapBuilder.FindCity("BanesCitadel");
        World.Current.AddCity(city2, tile2);

        // Act
        var gameSnapshot = Game.Current.Snapshot();

        // Assert
        Assert.That(gameSnapshot, Is.Not.Null);
        Assert.That(gameSnapshot.World, Is.Not.Null);

        // Cities
        Assert.That(gameSnapshot.World.Cities, Is.Not.Null);
        EntityValidator.ValidateCities(World.Current.GetCities(), gameSnapshot.World.Cities);

        // Tiles
        Assert.That(gameSnapshot.World.Tiles, Is.Not.Null);
        EntityValidator.ValidateTiles(World.Current, gameSnapshot.World.Tiles,
            gameSnapshot.World.MapXUpperBound, gameSnapshot.World.MapYUpperBound);
    }

    [Test]
    public void Snapshot_DefaultWorldWithRuins_AlliesAndArtifact()
    {
        // Assemble
        var tile1 = World.Current.Map[2, 2];
        var location1 = MapBuilder.FindLocation("Stonehenge");
        location1.Boon = new AlliesBoon(ModFactory.FindArmyInfo("Devils"));
        World.Current.AddLocation(location1, tile1);

        var tile2 = World.Current.Map[2, 3];
        var location2 = MapBuilder.FindLocation("CryptKeeper");
        var artifact = new Artifact(ModFactory.FindArtifactInfo("Firesword"));
        location2.Boon = new ArtifactBoon(artifact);
        location2.Monster = "Goose";
        World.Current.AddLocation(location2, tile2);

        // Act
        var gameSnapshot = Game.Current.Snapshot();

        // Assert            
        // Locations
        Assert.That(gameSnapshot.World.Locations, Is.Not.Null);
        EntityValidator.ValidateLocations(World.Current.GetLocations(), gameSnapshot.World.Locations);

        // Tiles
        Assert.That(gameSnapshot.World.Tiles, Is.Not.Null);
        EntityValidator.ValidateTiles(World.Current, gameSnapshot.World.Tiles,
            gameSnapshot.World.MapXUpperBound, gameSnapshot.World.MapYUpperBound);
    }

    [Test]
    public void Snapshot_DefaultWorldWithLibrary_Success()
    {
        // Assemble
        var tile1 = World.Current.Map[2, 2];
        var location1 = MapBuilder.FindLocation("Suzzallo");
        World.Current.AddLocation(location1, tile1);

        // Act
        var gameSnapshot = Game.Current.Snapshot();

        // Assert            
        // Locations
        Assert.That(gameSnapshot.World.Locations, Is.Not.Null);
        EntityValidator.ValidateLocations(World.Current.GetLocations(), gameSnapshot.World.Locations);

        // Tiles
        Assert.That(gameSnapshot.World.Tiles, Is.Not.Null);
        EntityValidator.ValidateTiles(World.Current, gameSnapshot.World.Tiles,
            gameSnapshot.World.MapXUpperBound, gameSnapshot.World.MapYUpperBound);
    }

    [Test]
    public void Snapshot_DefaultWorldWithSage_Success()
    {
        // Assemble
        var tile1 = World.Current.Map[2, 2];
        var location1 = MapBuilder.FindLocation("SagesHut");
        World.Current.AddLocation(location1, tile1);

        // Act
        var gameSnapshot = Game.Current.Snapshot();

        // Assert            
        // Locations
        Assert.That(gameSnapshot.World.Locations, Is.Not.Null);
        EntityValidator.ValidateLocations(World.Current.GetLocations(), gameSnapshot.World.Locations);

        // Tiles
        Assert.That(gameSnapshot.World.Tiles, Is.Not.Null);
        EntityValidator.ValidateTiles(World.Current, gameSnapshot.World.Tiles,
            gameSnapshot.World.MapXUpperBound, gameSnapshot.World.MapYUpperBound);
    }

    [Test]
    public void Snapshot_DefaultWorldWithTemples_Success()
    {
        // Assemble
        var tile1 = World.Current.Map[2, 2];
        var location1 = MapBuilder.FindLocation("TempleDog");
        World.Current.AddLocation(location1, tile1);
        var tile2 = World.Current.Map[2, 3];
        var location2 = MapBuilder.FindLocation("TempleCat");
        World.Current.AddLocation(location2, tile2);

        // Act
        var gameSnapshot = Game.Current.Snapshot();

        // Assert            
        // Locations
        Assert.That(gameSnapshot.World.Locations, Is.Not.Null);
        EntityValidator.ValidateLocations(World.Current.GetLocations(), gameSnapshot.World.Locations);

        // Tiles
        Assert.That(gameSnapshot.World.Tiles, Is.Not.Null);
        EntityValidator.ValidateTiles(World.Current, gameSnapshot.World.Tiles,
            gameSnapshot.World.MapXUpperBound, gameSnapshot.World.MapYUpperBound);
    }

    [Test]
    public void Load_Random_GroundhogsDay()
    {
        // Assemble
        var history1 = new List<int>();
        var history2 = new List<int>();
        var snapshot = Game.Current.Snapshot();

        // Act                        
        // Before load
        for (var i = 0; i < 100; i++)
        {
            history1.Add(Game.Current.Random.Next());
        }

        GameFactory.Load(snapshot);

        // After load
        for (var i = 0; i < 100; i++)
        {
            history2.Add(Game.Current.Random.Next());
        }

        // Assert
        for (var i = 0; i < 100; i++)
        {
            Assert.That(history2[i], Is.EqualTo(history1[i]));
        }
    }

    [Test]
    public void Load_RestoresLocationsFromOneLocationModRead()
    {
        var crypt = MapBuilder.FindLocation("CryptKeeper");
        crypt.Boon = new ArtifactBoon(new Artifact(ModFactory.FindArtifactInfo("Firesword")));
        crypt.Monster = "Goose";
        World.Current.AddLocation(crypt, World.Current.Map[2, 3]);
        var temple = MapBuilder.FindLocation("TempleCat");
        temple.Searched = true;
        World.Current.AddLocation(temple, World.Current.Map[3, 3]);
        var snapshot = Game.Current.Snapshot();
        var buildersBefore = LocationFactory.BuildersCreatedOnThread;

        GameFactory.Load(snapshot);

        var loaded = World.Current.GetLocations();
        EntityValidator.ValidateLocations(loaded, snapshot.World.Locations);
        Assert.That(loaded.Find(l => l.ShortName == "TempleCat").Searched, Is.True);
        Assert.That(loaded.Find(l => l.ShortName == "CryptKeeper").Monster, Is.EqualTo("Goose"));
        // Performance guard: one location-mod read per world load, not one per location.
        Assert.That(LocationFactory.BuildersCreatedOnThread - buildersBefore, Is.EqualTo(1));
    }
    [Test]
    public void Load_ArtifactBoonsGetFreshInfosFromOneArtifactModRead()
    {
        var stonehenge = MapBuilder.FindLocation("Stonehenge");
        stonehenge.Boon = new ArtifactBoon(new Artifact(ModFactory.FindArtifactInfo("Firesword")));
        World.Current.AddLocation(stonehenge, World.Current.Map[2, 2]);
        var crypt = MapBuilder.FindLocation("CryptKeeper");
        crypt.Boon = new ArtifactBoon(new Artifact(ModFactory.FindArtifactInfo("Firesword")));
        World.Current.AddLocation(crypt, World.Current.Map[2, 3]);
        var snapshot = Game.Current.Snapshot();
        var readsBefore = ModFactory.ArtifactInfoFileReadsOnThread;

        GameFactory.Load(snapshot);

        Assert.That(ModFactory.ArtifactInfoFileReadsOnThread - readsBefore, Is.EqualTo(1));
        var expected = ModFactory.FindArtifactInfo("Firesword");
        var infos = World.Current.GetLocations()
            .FindAll(l => l.ShortName == "Stonehenge" || l.ShortName == "CryptKeeper")
            .ConvertAll(l => ((ArtifactBoon)l.Boon).Artifact.Info);
        Assert.That(infos, Has.Count.EqualTo(2));
        foreach (var info in infos)
        {
            Assert.That(info.ShortName, Is.EqualTo(expected.ShortName));
            Assert.That(info.DisplayName, Is.EqualTo(expected.DisplayName));
            Assert.That(info.CombatBonus, Is.EqualTo(expected.CombatBonus));
            Assert.That(info.CommandBonus, Is.EqualTo(expected.CommandBonus));
            Assert.That(info.Interaction, Is.EqualTo(expected.Interaction));
        }

        // Each lookup still yields its own instance, as a per-lookup parse did.
        Assert.That(infos[1], Is.Not.SameAs(infos[0]));
    }
    [TestCase(false)]
    [TestCase(true)]
    public void Load_BlessingsReferenceRestoredWorldAndCanBeSavedAgain(bool replaceWorld)
    {
        var temple = MapBuilder.FindLocation("TempleCat");
        World.Current.AddLocation(temple, World.Current.Map[2, 3]);
        var player = Game.Current.Players[0];
        player.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), World.Current.Map[2, 2]);
        var army = player.GetArmies()[0];
        army.BlessedAt.Add(temple);
        int strength = army.Strength;
        var snapshot = Game.Current.Snapshot();
        if (replaceWorld) Game.CreateDefaultGame(TestUtilities.DefaultTestWorld);

        GameFactory.Load(snapshot);

        var loaded = Game.Current.Players[0].GetArmies()[0];
        var loadedTemple = World.Current.GetLocations().Find(l => l.ShortName == temple.ShortName);
        Assert.That(loaded.BlessedAt, Has.Count.EqualTo(1));
        Assert.That(loaded.BlessedAt[0], Is.SameAs(loadedTemple));
        Assert.That(loaded.BlessedAt[0], Is.Not.SameAs(temple));
        Assert.That(loaded.Strength, Is.EqualTo(strength));
        var resaved = Game.Current.Snapshot();
        Assert.That(resaved.Players[0].Armies[0].BlessedAtShortNames, Is.EqualTo(new[] { temple.ShortName }));
        GameFactory.Load(resaved);
        Assert.DoesNotThrow(() => Game.Current.Snapshot());
    }

    [Test]
    public void DeterministicRandom_MatchesSeededSystemRandomSequence()
    {
        foreach (var seed in new[] { int.MinValue, -1, 0, 1, 1990, int.MaxValue })
        {
            var expected = new Random(seed);
            var actual = new DeterministicRandom(seed);

            for (var i = 0; i < 100; i++)
            {
                Assert.Multiple(() =>
                {
                    Assert.That(actual.Next(), Is.EqualTo(expected.Next()), $"Next diverged for seed {seed}.");
                    Assert.That(actual.Next(3, 97), Is.EqualTo(expected.Next(3, 97)),
                        $"Next(min,max) diverged for seed {seed}.");
                    Assert.That(actual.NextDouble(), Is.EqualTo(expected.NextDouble()),
                        $"NextDouble diverged for seed {seed}.");
                });
            }
        }
    }
}
