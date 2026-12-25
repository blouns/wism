using System;
using NUnit.Framework;
using Wism.Client.Core;
using Wism.Client.Core.Boons;
using Wism.Client.Data.Entities;
using Wism.Client.Factories;
using Wism.Client.MapObjects;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.Unit;

[TestFixture]
public class LoadPreparationTests
{
    [SetUp]
    public void Setup()
    {
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        Game.CreateDefaultGame(TestUtilities.DefaultTestWorld);
    }

    [TestCase("war")]
    [TestCase("path")]
    [TestCase("movement")]
    [TestCase("traversal")]
    [TestCase("assembly")]
    public void UnknownStrategyCannotReplaceCampaign(string field)
    {
        var game = Game.Current;
        var world = World.Current;
        var random = game.Random;
        var id = ArmyFactory.LastId;
        var snapshot = game.Snapshot();
        switch (field)
        {
            case "war": snapshot.WarStrategy.TypeName = "Unknown"; break;
            case "path": snapshot.PathingStrategy.TypeName = "Unknown"; break;
            case "movement": snapshot.MovementStrategies[0].TypeName = "Unknown"; break;
            case "traversal": snapshot.TraversalStrategies[0].TypeName = "Unknown"; break;
            case "assembly": snapshot.WarStrategy.AssemblyName = "Missing"; break;
        }
        Assert.Throws<Wism.Client.Data.SaveCompatibilityException>(() => GameFactory.ValidateLoad(snapshot));
        Assert.Throws<Wism.Client.Data.SaveCompatibilityException>(() => GameFactory.Load(snapshot));
        Assert.That(Game.Current, Is.SameAs(game));
        Assert.That(World.Current, Is.SameAs(world));
        Assert.That(Game.Current.Random, Is.SameAs(random));
        Assert.That(ArmyFactory.LastId, Is.EqualTo(id));
        Assert.DoesNotThrow(() => GameFactory.Load(game.Snapshot()));
    }

    [TestCase("unknown")]
    [TestCase("assembly")]
    [TestCase("unexpected payload")]
    public void RejectsUnsupportedSiteRewardBeforeLoadingWorld(string field)
    {
        var game = Game.Current;
        var world = World.Current;
        var snapshot = game.Snapshot();
        var reward = new BoonEntity
        {
            BoonTypeName = typeof(GoldBoon).FullName,
            BoonAssemblyName = typeof(GoldBoon).Assembly.FullName
        };
        Assert.That(BoonFactory.Load(reward), Is.TypeOf<GoldBoon>());
        if (field == "unknown") reward.BoonTypeName = "Unknown";
        if (field == "assembly") reward.BoonAssemblyName = "Missing";
        if (field == "unexpected payload") reward.ArtifactShortName = "Unexpected";
        snapshot.World.Locations = new[] { new LocationEntity { Boon = reward } };
        Assert.Throws<Wism.Client.Data.SaveCompatibilityException>(() => BoonFactory.Load(reward));
        Assert.Throws<Wism.Client.Data.SaveCompatibilityException>(() => GameFactory.Load(snapshot));
        Assert.That(Game.Current, Is.SameAs(game));
        Assert.That(World.Current, Is.SameAs(world));
        Assert.DoesNotThrow(() => GameFactory.Load(game.Snapshot()));
    }

    [TestCase("index")]
    [TestCase("clan")]
    [TestCase("size")]
    [TestCase("coordinate")]
    [TestCase("occupant")]
    [TestCase("state")]
    public void InvalidCampaignCannotBePublished(string field)
    {
        var game = Game.Current;
        var world = World.Current;
        var snapshot = game.Snapshot();
        switch (field)
        {
            case "index": snapshot.CurrentPlayerIndex = snapshot.Players.Length; break;
            case "clan": snapshot.Players[1].ClanShortName = snapshot.Players[0].ClanShortName; break;
            case "size": snapshot.World.MapXUpperBound++; break;
            case "coordinate": snapshot.World.Tiles[0].X = -1; break;
            case "occupant": snapshot.World.Tiles[0].ArmyIds = new[] { int.MaxValue }; break;
            case "state": snapshot.GameState = (GameState)9999; break;
        }
        Assert.Throws<Wism.Client.Data.SaveCompatibilityException>(() => GameFactory.Load(snapshot));
        Assert.That(Game.Current, Is.SameAs(game));
        Assert.That(World.Current, Is.SameAs(world));
        Assert.DoesNotThrow(() => GameFactory.Load(game.Snapshot()));
    }

    [TestCase("valid")]
    [TestCase("random")]
    [TestCase("terrain")]
    public void ValidateLoad_PreservesLiveStateOnSuccessAndFailure(string failure)
    {
        var game = Game.Current;
        var world = World.Current;
        var random = game.Random;
        var id = ArmyFactory.LastId;
        var snapshot = game.Snapshot();
        snapshot.LastArmyId = id + 100;
        if (failure == "random") snapshot.Random = null;
        if (failure == "terrain") snapshot.World.Tiles[0].TerrainShortName = "MissingTerrain";

        if (failure != "valid") Assert.Catch(() => GameFactory.ValidateLoad(snapshot));
        else Assert.DoesNotThrow(() => GameFactory.ValidateLoad(snapshot));

        Assert.That(Game.Current, Is.SameAs(game));
        Assert.That(World.Current, Is.SameAs(world));
        Assert.That(Game.Current.Random, Is.SameAs(random));
        Assert.That(ArmyFactory.LastId, Is.EqualTo(id));
        Assert.DoesNotThrow(() => GameFactory.Load(game.Snapshot()));
        Assert.That(Game.Current, Is.Not.SameAs(game), "A later real load still publishes.");
    }
}
