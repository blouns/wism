using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Wism.Client.Core;
using Wism.Client.Data;
using Wism.Client.Data.Entities;
using Wism.Client.Factories;
using Wism.Client.Modules;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.Unit;

[TestFixture]
public sealed class HeroRecruitmentPersistenceTests
{
    [SetUp]
    public void StartCampaign()
    {
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        ModFactory.ResetCache();
        Game.CreateDefaultGame(TestUtilities.DefaultTestWorld);
    }

    [TearDown]
    public void ClearCache() => ModFactory.ResetCache();

    private static string Draw(int seat) => Game.Current.Players[seat].RecruitHeroStrategy.GetHeroName();

    private static string ContinueCampaign()
    {
        var names = Enumerable.Range(0, 45).Select(i => Draw(i % 2)).ToArray();
        return JsonConvert.SerializeObject(new { names, Game.Current.Snapshot().Random });
    }

    [TestCase(true, true)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(false, false)]
    public void SaveRestoresSharedNameOrderAndRandomStream(bool hired, bool restart)
    {
        if (hired) Game.Current.Players[0].HireHero(World.Current.Map[2, 2]);
        var checkpoint = Game.Current.Snapshot();
        var expected = ContinueCampaign();
        var payload = new JObject
        {
            ["SaveFormat"] = JObject.FromObject(SaveFileFormat.CreateMetadata("test")),
            ["WismGameEntity"] = JObject.FromObject(checkpoint)
        };
        var file = SaveEnvelope.Seal(payload.ToString(), "campaign");
        var restored = SaveFileFormat.Read(file)["WismGameEntity"].ToObject<GameEntity>();
        if (restart) ModFactory.ResetCache();
        GameFactory.ValidateLoad(restored);
        GameFactory.Load(restored);
        Assert.That(ContinueCampaign(), Is.EqualTo(expected));
    }

    [Test]
    public void FreshCampaignDoesNotInheritPreviousNameOrder()
    {
        var expected = ContinueCampaign();
        Game.CreateDefaultGame(TestUtilities.DefaultTestWorld);
        Assert.That(ContinueCampaign(), Is.EqualTo(expected));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void PreflightUsesSavedRosterWithoutReplacingLiveNamesOrAdvancingGame(bool warm)
    {
        Draw(0);
        var live = Game.Current;
        var activeRoot = ModFactory.ModPath;
        var activeFile = Path.Combine(activeRoot, ModFactory.HeroPath);
        var names = ModFactory.LoadHeroNames(activeFile);
        var original = names.ToArray();
        Assert.That(original.Length, Is.GreaterThan(2));
        var before = JsonConvert.SerializeObject(live.Snapshot().Random);
        var snapshot = live.Snapshot();
        var folder = Directory.CreateTempSubdirectory();
        var file = Path.Combine(folder.FullName, ModFactory.HeroPath);
        try
        {
            if (!warm) ModFactory.ResetCache();
            File.WriteAllText(file, "{\"HeroNames\":[\"Amber\",\"Rowan\"]}");
            Assert.Throws<SaveCompatibilityException>(() => GameFactory.ValidateSnapshotData(snapshot, folder.FullName));
            snapshot.HeroRecruitment.Order = new[] { 1, 0 };
            snapshot.HeroRecruitment.NextIndex = 1;
            GameFactory.ValidateSnapshotData(snapshot, folder.FullName);
            File.WriteAllText(file, "{\"HeroNames\":[]}");
            Assert.Throws<SaveCompatibilityException>(() => GameFactory.ValidateSnapshotData(snapshot, folder.FullName));
            File.Delete(file);
            Assert.Throws<SaveCompatibilityException>(() => GameFactory.ValidateSnapshotData(snapshot, folder.FullName));
            snapshot.HeroRecruitment = null;
            GameFactory.ValidateSnapshotData(snapshot, folder.FullName);
            Assert.That(Game.Current, Is.SameAs(live));
            Assert.That(ModFactory.ModPath, Is.EqualTo(activeRoot));
            var current = ModFactory.LoadHeroNames(activeFile);
            if (warm) Assert.That(current, Is.SameAs(names));
            Assert.That(current, Is.EqualTo(original));
            Assert.That(JsonConvert.SerializeObject(live.Snapshot().Random), Is.EqualTo(before));
        }
        finally
        {
            File.Delete(file);
            folder.Delete();
        }
    }

    [Test]
    public void LoadingDoesNotShareTheSnapshotOrAdvanceTheLiveCampaign()
    {
        Draw(0);
        var saved = Game.Current.Snapshot();
        var expected = ContinueCampaign();
        GameFactory.Load(saved);
        GameFactory.ValidateLoad(saved);
        saved.HeroRecruitment.Order[0] = -1;
        saved.HeroRecruitment.NextIndex = -1;
        Assert.That(ContinueCampaign(), Is.EqualTo(expected));
    }

    [TestCase("short")]
    [TestCase("duplicate")]
    [TestCase("negative")]
    [TestCase("large")]
    [TestCase("missing")]
    [TestCase("cursor")]
    [TestCase("pastEnd")]
    public void BadOrderFailsWithoutReplacingGameOrChangingNextOffer(string damage)
    {
        Draw(0);
        var live = Game.Current;
        var before = JsonConvert.SerializeObject(live.Snapshot().Random);
        var pool = live.Snapshot().HeroRecruitment;
        var saved = live.Snapshot();
        var bad = saved.HeroRecruitment;
        switch (damage)
        {
            case "short": bad.Order = bad.Order.Skip(1).ToArray(); break;
            case "duplicate": bad.Order[0] = bad.Order[1]; break;
            case "negative": bad.Order[0] = -1; break;
            case "large": bad.Order[0] = bad.Order.Length; break;
            case "missing": bad.Order = null; break;
            case "cursor": bad.NextIndex = -1; break;
            case "pastEnd": bad.NextIndex = bad.Order.Length; break;
        }
        Assert.Throws<SaveCompatibilityException>(() => GameFactory.ValidateLoad(saved));
        Assert.Throws<SaveCompatibilityException>(() => GameFactory.Load(saved));
        Assert.That(Game.Current, Is.SameAs(live));
        Assert.That(JsonConvert.SerializeObject(live.Snapshot().Random), Is.EqualTo(before));
        Assert.That(live.Snapshot().HeroRecruitment.Order, Is.EqualTo(pool.Order));
        Assert.That(live.Snapshot().HeroRecruitment.NextIndex, Is.EqualTo(pool.NextIndex));
    }

    [Test]
    public void OlderCampaignUsesTheSameFallbackAfterRestart()
    {
        Draw(0);
        var legacy = JObject.FromObject(Game.Current.Snapshot());
        legacy.Remove("HeroRecruitment");
        var json = new JObject
        {
            ["SaveFormat"] = new JObject
            {
                ["Format"] = SaveFileFormat.FormatName, ["SchemaVersion"] = 2, ["MinimumReaderVersion"] = 2
            },
            ["WismGameEntity"] = legacy
        }.ToString();
        GameEntity Read() => SaveFileFormat.Read(json)["WismGameEntity"].ToObject<GameEntity>();
        GameFactory.Load(Read());
        var expected = ContinueCampaign();
        ModFactory.ResetCache();
        GameFactory.Load(Read());
        Assert.That(ContinueCampaign(), Is.EqualTo(expected));
        Assert.That(SaveFileFormat.Read(json)["WismGameEntity"]["HeroRecruitment"], Is.Null);
    }
}
