using System;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Wism.Client.Core;
using Wism.Client.Data.Entities;
using Wism.Client.Factories;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Persistence;
using Wism.Client.Test.Common;

namespace Wism.Client.Test.Unit;

[TestFixture]
[NonParallelizable]
public sealed class RecoveryPersistenceTests
{
    private string directory;
    private string manualPath;
    private RecoverySavePolicy policy;
    private FaultingFiles files;
    private AtomicSaveStore store;
    private AuthorizedSaveStore manual;
    private HumanTurnAutosave autosave;
    private bool ownsDirectory;

    [SetUp]
    public void SetUp()
    {
        directory = Path.Combine(TestContext.CurrentContext.TestDirectory,
            "RecoveryPersistenceTests", TestContext.CurrentContext.Test.ID);
        Assert.That(Directory.Exists(directory), Is.False, "A previous run did not clean this test-owned directory.");
        Directory.CreateDirectory(directory);
        ownsDirectory = true;
        manualPath = Path.Combine(directory, "WISM1.SAV");
        policy = new RecoverySavePolicy();
        files = new FaultingFiles();
        store = new AtomicSaveStore(files);
        manual = new AuthorizedSaveStore(policy, store);
        autosave = new HumanTurnAutosave(directory, policy, store);
    }

    [TearDown]
    public void TearDown()
    {
        if (ownsDirectory && Directory.Exists(directory)) Directory.Delete(directory, true);
        ownsDirectory = false;
    }

    [Test]
    public void ManualSave_UnknownContextRefusesBeforeSerializationOrDiskMutation()
    {
        File.WriteAllText(manualPath, "old manual");
        var serialized = false;
        Assert.Throws<InvalidOperationException>(() => manual.Save(null, manualPath, () =>
        {
            serialized = true;
            return "{}";
        }));
        Assert.That(serialized, Is.False);
        Assert.That(File.ReadAllText(manualPath), Is.EqualTo("old manual"));
        Assert.That(files.WriteAttempts, Is.Zero);
    }

    [Test]
    public void ManualSave_TransitionRevokesPermitAndRejectsLateIdleCallback()
    {
        var epoch = Rebuild();
        var permit = policy.AttestCommittedHumanIdle(epoch, "Sirians");
        manual.Save(permit, manualPath, () => "first");
        var next = policy.BeginTransition(epoch);
        Assert.Throws<InvalidOperationException>(() => manual.Save(permit, manualPath, () => "partial"));
        Assert.Throws<InvalidOperationException>(() => policy.AttestCommittedHumanIdle(epoch, "Sirians"));
        var committed = policy.AttestCommittedHumanIdle(next, "Sirians");
        manual.Save(committed, manualPath, () => "committed");
        Assert.That(File.ReadAllText(manualPath), Is.EqualTo("committed"));
    }

    [Test]
    public void Transition_StaleOwnerCannotAdvanceTheCurrentEpoch()
    {
        var oldContext = Rebuild();
        var oldRevision = policy.BeginTransition(oldContext);
        var current = policy.BeginContextRebuild();
        policy.CompleteContextRebuild(current);
        var permit = policy.AttestCommittedHumanIdle(current, "Sirians");

        // Neither a replaced context nor an older revision of the same context may advance.
        Assert.Throws<InvalidOperationException>(() => policy.BeginTransition(oldContext));
        Assert.Throws<InvalidOperationException>(() => policy.BeginTransition(oldRevision));
        Assert.Throws<InvalidOperationException>(() => policy.BeginTransition(null));
        Assert.That(policy.GetCurrentPermit(), Is.SameAs(permit), "A refused stale owner leaves the current permit intact.");

        var next = policy.BeginTransition(current);
        Assert.Throws<InvalidOperationException>(() => policy.BeginTransition(current), "Each epoch advances once.");
        Assert.Throws<InvalidOperationException>(() => policy.GetCurrentPermit());
        Assert.That(next.SessionId, Is.EqualTo(current.SessionId));
        Assert.That(next.Revision, Is.EqualTo(current.Revision + 1));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ManualSave_FaultBeforeOrAfterMutationCannotBeAuthorizedBySerializableState(bool afterMutation)
    {
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        Game.CreateDefaultGame(TestUtilities.DefaultTestWorld);
        var epoch = Rebuild();
        var permit = policy.AttestCommittedHumanIdle(epoch, "Sirians");
        manual.Save(permit, manualPath, () => JsonConvert.SerializeObject(Game.Current.Snapshot()));
        var original = File.ReadAllBytes(manualPath);
        epoch = policy.BeginTransition(epoch);
        if (afterMutation) Game.Current.Players[0].Gold += 11;
        policy.Fault();

        Assert.That(JsonConvert.SerializeObject(Game.Current.Snapshot()), Is.Not.Empty,
            "Even partial game state can still serialize successfully.");
        Assert.Throws<InvalidOperationException>(() => policy.AttestCommittedHumanIdle(epoch, "Sirians"));
        Assert.Throws<InvalidOperationException>(() =>
            manual.Save(permit, manualPath, () => JsonConvert.SerializeObject(Game.Current.Snapshot())));
        Assert.That(File.ReadAllBytes(manualPath), Is.EqualTo(original));
    }

    [Test]
    public void Fault_ReadSuccessDoesNotReset_OnlyFreshCompletedRebuildCanReset()
    {
        var oldEpoch = Rebuild();
        var oldPermit = policy.AttestCommittedHumanIdle(oldEpoch, "Sirians");
        manual.Save(oldPermit, manualPath, () => "{}");
        policy.Fault();
        Assert.That(store.Read(manualPath), Is.EqualTo("{}"));
        Assert.That(policy.IsFaulted, Is.True);
        Assert.Throws<InvalidOperationException>(() => policy.CompleteContextRebuild(oldEpoch));

        var rebuilding = policy.BeginContextRebuild();
        Assert.That(policy.IsFaulted, Is.True);
        Assert.Throws<InvalidOperationException>(() => policy.AttestCommittedHumanIdle(rebuilding, "Sirians"));
        policy.CompleteContextRebuild(rebuilding);
        Assert.That(policy.IsFaulted, Is.False);
        Assert.That(rebuilding.SessionId, Is.Not.EqualTo(oldEpoch.SessionId));
        Assert.Throws<InvalidOperationException>(() => manual.Save(oldPermit, manualPath, () => "stale"));
        Assert.Throws<InvalidOperationException>(() => policy.AttestCommittedHumanIdle(oldEpoch, "Sirians"));
        manual.Save(policy.AttestCommittedHumanIdle(rebuilding, "Sirians"), manualPath, () => "rebuilt");
        Assert.That(store.Read(manualPath), Is.EqualTo("rebuilt"));
    }

    [Test]
    public void Fault_DuringRebuildCannotBeClearedByItsLateCompletion()
    {
        var epoch = policy.BeginContextRebuild();
        policy.Fault();
        Assert.Throws<InvalidOperationException>(() => policy.CompleteContextRebuild(epoch));
        Assert.That(policy.IsFaulted, Is.True);
    }

    [Test]
    public void ManualSave_PermitFromAnotherOwnerIsRefused()
    {
        var other = new RecoverySavePolicy();
        var epoch = other.BeginContextRebuild();
        other.CompleteContextRebuild(epoch);
        var permit = other.AttestCommittedHumanIdle(epoch, "Sirians");
        Rebuild();
        Assert.Throws<InvalidOperationException>(() => manual.Save(permit, manualPath, () => "{}"));
        Assert.That(files.WriteAttempts, Is.Zero);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ManualSave_InvalidationDuringSerializationCannotPublish(bool fault)
    {
        var permit = Permit();
        File.WriteAllText(manualPath, "old");
        Assert.Throws<InvalidOperationException>(() => manual.Save(permit, manualPath, () =>
        {
            if (fault) policy.Fault();
            else policy.BeginTransition(permit.Epoch);
            return "invalidated";
        }));
        Assert.That(File.ReadAllText(manualPath), Is.EqualTo("old"));
        Assert.That(files.WriteAttempts, Is.Zero);
    }

    [Test]
    public void ManualSave_SerializationFailureDoesNotReplaceOldSave()
    {
        var permit = Permit();
        manual.Save(permit, manualPath, () => "old");
        Assert.Throws<InvalidDataException>(() => manual.Save(permit, manualPath,
            () => throw new InvalidDataException("injected snapshot failure")));
        Assert.That(store.Read(manualPath), Is.EqualTo("old"));
        AssertNoTemporaryFiles();
    }

    [TestCase("write")]
    [TestCase("replace")]
    public void ManualSave_StorageFailurePreservesPublishedSave(string failure)
    {
        var permit = Permit();
        manual.Save(permit, manualPath, () => "old");
        files.Failure = failure;
        Assert.Throws<IOException>(() => manual.Save(permit, manualPath, () => "new"));
        Assert.That(store.Read(manualPath), Is.EqualTo("old"));
        AssertNoTemporaryFiles();
    }

    [Test]
    public void Autosave_OnePerLivingHumanBoundary_IncludingReentryAndMultipleHumans()
    {
        var epoch = Rebuild();
        var first = policy.AttestCommittedHumanIdle(epoch, "Sirians");
        Assert.That(autosave.SaveAtHumanTurnStart(first, 4, false, () => "not a living human"), Is.False);
        Assert.That(files.WriteAttempts, Is.Zero);
        Assert.That(autosave.SaveAtHumanTurnStart(first, 4, true, () => "first"), Is.True);
        var second = policy.AttestCommittedHumanIdle(policy.BeginTransition(epoch), "Dwarves");
        Assert.That(autosave.SaveAtHumanTurnStart(second, 4, true, () => "second human"), Is.True);
        var reentry = policy.AttestCommittedHumanIdle(policy.BeginTransition(second.Epoch), "Sirians");
        autosave = new HumanTurnAutosave(directory, policy, store);
        Assert.That(autosave.SaveAtHumanTurnStart(reentry, 4, true,
            () => throw new InvalidOperationException("duplicate boundary serialized")), Is.False);
        Assert.That(autosave.SaveAtHumanTurnStart(reentry, 3, true, () => "late callback"), Is.False);
        Assert.That(autosave.ReadGeneration(false).SnapshotJson, Is.EqualTo("second human"));
        Assert.That(autosave.ReadGeneration(true).SnapshotJson, Is.EqualTo("first"));
    }

    [Test]
    public void Autosave_NewSessionWithSameTurnIsDistinct_AndRestoredTurnIsSuppressed()
    {
        var permit = Permit();
        autosave.SaveAtHumanTurnStart(permit, 4, true, () => "old session");
        var loaded = Permit();
        autosave.SuppressRestoredTurn(loaded, 4);
        Assert.That(autosave.SaveAtHumanTurnStart(loaded, 4, true, () => "loaded midway"), Is.False);
        Assert.That(autosave.ReadGeneration(false).SnapshotJson, Is.EqualTo("old session"));
        Assert.That(autosave.SaveAtHumanTurnStart(loaded, 5, true, () => "next real startup"), Is.True);
        var freshGame = Permit();
        Assert.That(autosave.SaveAtHumanTurnStart(freshGame, 5, true, () => "fresh session"), Is.True);
        Assert.That(autosave.ReadGeneration(true).SnapshotJson, Is.EqualTo("next real startup"));
    }

    [TestCase("write")]
    [TestCase("replace")]
    public void Autosave_StorageFailurePreservesBothGenerationsAndCanRetryBoundary(string failure)
    {
        SeedAutosaves(out var permit);
        var original = File.ReadAllBytes(Path.Combine(directory, HumanTurnAutosave.Filename));
        files.Failure = failure;
        Assert.Throws<IOException>(() => autosave.SaveAtHumanTurnStart(permit, 3, true, () => "three"));
        Assert.That(File.ReadAllBytes(Path.Combine(directory, HumanTurnAutosave.Filename)), Is.EqualTo(original));
        Assert.That(autosave.ReadGeneration(false).SnapshotJson, Is.EqualTo("two"));
        Assert.That(autosave.ReadGeneration(true).SnapshotJson, Is.EqualTo("one"));
        AssertNoTemporaryFiles();

        files.Failure = null;
        Assert.That(autosave.SaveAtHumanTurnStart(permit, 3, true, () => "three"), Is.True);
        Assert.That(autosave.ReadGeneration(false).SnapshotJson, Is.EqualTo("three"));
        Assert.That(autosave.ReadGeneration(true).SnapshotJson, Is.EqualTo("two"));
        Assert.That(Directory.GetFiles(directory), Has.Length.EqualTo(1));
    }

    [TestCase("write")]
    [TestCase("move")]
    public void Autosave_FirstPublicationFailureLeavesManualSlotsUntouched(string failure)
    {
        var permit = Permit();
        for (var slot = 1; slot <= 8; slot++)
            File.WriteAllText(Path.Combine(directory, $"WISM{slot}.SAV"), $"manual {slot}");
        files.Failure = failure;
        Assert.Throws<IOException>(() => autosave.SaveAtHumanTurnStart(permit, 1, true, () => "first"));
        Assert.That(File.Exists(Path.Combine(directory, HumanTurnAutosave.Filename)), Is.False);
        AssertNoTemporaryFiles();
        files.Failure = null;
        autosave.SaveAtHumanTurnStart(permit, 1, true, () => "first");
        autosave.SaveAtHumanTurnStart(permit, 2, true, () => "second");
        for (var slot = 1; slot <= 8; slot++)
            Assert.That(File.ReadAllText(Path.Combine(directory, $"WISM{slot}.SAV")), Is.EqualTo($"manual {slot}"));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Autosave_CaptureFailureOrFaultPreservesPair(bool fault)
    {
        SeedAutosaves(out var permit);
        var original = File.ReadAllBytes(Path.Combine(directory, HumanTurnAutosave.Filename));
        if (fault)
            Assert.Throws<InvalidOperationException>(() => autosave.SaveAtHumanTurnStart(permit, 3, true, () =>
            {
                policy.Fault();
                return "serializable but partial";
            }));
        else
            Assert.Throws<InvalidDataException>(() => autosave.SaveAtHumanTurnStart(permit, 3, true,
                () => throw new InvalidDataException("injected capture failure")));
        Assert.That(File.ReadAllBytes(Path.Combine(directory, HumanTurnAutosave.Filename)), Is.EqualTo(original));
    }

    [Test]
    public void Autosave_CorruptCatalogIsNotSilentlyOverwritten()
    {
        SeedAutosaves(out var permit);
        var path = Path.Combine(directory, HumanTurnAutosave.Filename);
        File.WriteAllText(path, "{\"Version\":99}");
        Assert.Throws<InvalidDataException>(() => autosave.SaveAtHumanTurnStart(permit, 3, true, () => "new"));
        Assert.That(File.ReadAllText(path), Is.EqualTo("{\"Version\":99}"));
    }

    [Test]
    public void Autosave_FirstGenerationHasNoInventedPrior()
    {
        autosave.SaveAtHumanTurnStart(Permit(), 1, true, () => "one");
        Assert.That(autosave.ReadGeneration(false).SnapshotJson, Is.EqualTo("one"));
        Assert.Throws<FileNotFoundException>(() => autosave.ReadGeneration(true));
    }

    [Test]
    public void Autosave_RealGameRoundTripPreservesRngArmiesItemsProductionAndSitesWithoutStartup()
    {
        Environment.CurrentDirectory = TestContext.CurrentContext.TestDirectory;
        Game.CreateDefaultGame(TestUtilities.DefaultTestWorld);
        var player = Game.Current.Players[0];
        var city = MapBuilder.FindCity("Marthos");
        World.Current.AddCity(city, World.Current.Map[1, 1]);
        player.ClaimCity(city);
        player.Gold = 1000000;
        Assert.That(city.Barracks.StartProduction(ModFactory.FindArmyInfo("LightInfantry")), Is.True);
        var tile = World.Current.Map[3, 3];
        var hero = player.HireHero(tile);
        player.ConscriptArmy(ModFactory.FindArmyInfo("LightInfantry"), tile);
        var artifact = Artifact.Create(ModFactory.FindArtifactInfo("Firesword"));
        tile.AddItem(artifact);
        hero.Take(artifact);
        var location = MapBuilder.FindLocation("Stonehenge");
        location.Searched = true;
        World.Current.AddLocation(location, World.Current.Map[4, 4]);
        _ = Game.Current.Random.Next();
        var expected = Game.Current.Snapshot();
        var permit = Permit();
        Assert.That(autosave.SaveAtHumanTurnStart(permit, player.Turn, true,
            () => JsonConvert.SerializeObject(Game.Current.Snapshot())), Is.True);
        AssertGameState(expected, Game.Current.Snapshot());

        var restored = JsonConvert.DeserializeObject<GameEntity>(autosave.ReadGeneration(false).SnapshotJson);
        GameFactory.Load(restored);
        AssertGameState(expected, Game.Current.Snapshot());
        var loaded = Permit();
        autosave.SuppressRestoredTurn(loaded, Game.Current.GetCurrentPlayer().Turn);
        Assert.That(autosave.SaveAtHumanTurnStart(loaded, player.Turn, true,
            () => throw new InvalidOperationException("startup must not replay")), Is.False);
        AssertGameState(expected, Game.Current.Snapshot());
    }

    private static void AssertGameState(GameEntity expected, GameEntity actual)
    {
        foreach (var pair in new[]
        {
            (Name: "Random", Expected: (object)expected.Random, Actual: (object)actual.Random),
            (Name: "Players", Expected: (object)expected.Players, Actual: (object)actual.Players),
            (Name: "World", Expected: (object)expected.World, Actual: (object)actual.World)
        })
            Assert.That(JToken.DeepEquals(JToken.FromObject(pair.Expected), JToken.FromObject(pair.Actual)),
                Is.True, pair.Name);
        Assert.That(actual.LastArmyId, Is.EqualTo(expected.LastArmyId));
        Assert.That(actual.CurrentPlayerIndex, Is.EqualTo(expected.CurrentPlayerIndex));
        Assert.That(actual.GameState, Is.EqualTo(expected.GameState));
    }

    private RecoverySavePolicy.ExecutionEpoch Rebuild()
    {
        var epoch = policy.BeginContextRebuild();
        policy.CompleteContextRebuild(epoch);
        return epoch;
    }

    private RecoverySavePolicy.SavePermit Permit() => policy.AttestCommittedHumanIdle(Rebuild(), "Sirians");

    [TestCase(true)]
    [TestCase(false)]
    public void Autosave_InvalidGenerationAllowsOtherReadButBlocksRotation(bool previous)
    {
        SeedAutosaves(out var permit);
        var path = Path.Combine(directory, HumanTurnAutosave.Filename);
        var catalog = JObject.Parse(File.ReadAllText(path));
        catalog[previous ? "Prior" : "Latest"]["SnapshotJson"] = "";
        File.WriteAllText(path, catalog.ToString());
        var before = File.ReadAllBytes(path);
        Assert.Throws<InvalidDataException>(() => autosave.ReadGeneration(previous));
        Assert.That(autosave.ReadGeneration(!previous).SnapshotJson, Is.EqualTo(previous ? "two" : "one"));
        Assert.Throws<InvalidDataException>(() => autosave.SaveAtHumanTurnStart(permit, 3, true, () => "three"));
        Assert.That(File.ReadAllBytes(path), Is.EqualTo(before));
    }

    [TestCase(1175)]
    [TestCase(32)]
    [TestCase(33)]
    public void Autosave_TransientReplacement_ReusesDurableSnapshot(int error)
    {
        SeedAutosaves(out var permit);
        files.ReplaceError = error;
        files.FailuresLeft = 2;
        var serializations = 0;
        var writes = files.WriteAttempts;
        Assert.That(autosave.SaveAtHumanTurnStart(permit, 3, true, () => (++serializations).ToString()), Is.True);
        Assert.That(autosave.SaveAtHumanTurnStart(permit, 3, true, () => "duplicate"), Is.False);
        Assert.That(serializations, Is.EqualTo(1));
        Assert.That(files.WriteAttempts, Is.EqualTo(writes + 1));
        Assert.That(autosave.ReadGeneration(false).SnapshotJson, Is.EqualTo("1"));
        Assert.That(autosave.ReadGeneration(true).SnapshotJson, Is.EqualTo("two"));
        AssertNoTemporaryFiles();
    }

    [TestCase(1175, 3)]
    [TestCase(32, 3)]
    [TestCase(5, 1)]
    [TestCase(1176, 1)]
    public void Autosave_ReplacementFailure_IsBoundedAndPreservesBothTurns(int error, int attempts)
    {
        SeedAutosaves(out var permit);
        var path = Path.Combine(directory, HumanTurnAutosave.Filename);
        var bytes = File.ReadAllBytes(path);
        files.ReplaceError = error;
        files.FailuresLeft = 10;
        var failure = Assert.Throws<IOException>(() => autosave.SaveAtHumanTurnStart(permit, 3, true, () => "three"));
        Assert.That(failure.HResult & 0xffff, Is.EqualTo(error));
        Assert.That(files.FailuresLeft, Is.EqualTo(10 - attempts));
        Assert.That(File.ReadAllBytes(path), Is.EqualTo(bytes));
        AssertNoTemporaryFiles();
        files.FailuresLeft = 0;
        Assert.That(autosave.SaveAtHumanTurnStart(permit, 3, true, () => "three"), Is.True);
        Assert.That(autosave.ReadGeneration(true).SnapshotJson, Is.EqualTo("two"));
    }

    [Test]
    public void Autosave_MissingDestinationAfterReplace_PublishesCompletePairOnce()
    {
        SeedAutosaves(out var permit);
        files.ReplaceError = 1176;
        files.FailuresLeft = 1;
        files.DisplaceDestination = true;
        int captures = 0;
        string Capture() { captures++; return "three"; }

        Assert.That(autosave.SaveAtHumanTurnStart(permit, 3, true, Capture), Is.True);
        Assert.That(autosave.ReadGeneration(false).SnapshotJson, Is.EqualTo("three"));
        Assert.That(autosave.ReadGeneration(true).SnapshotJson, Is.EqualTo("two"));
        Assert.That(autosave.SaveAtHumanTurnStart(permit, 3, true, Capture), Is.False);
        Assert.That(captures, Is.EqualTo(1));
        AssertNoTemporaryFiles();
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Autosave_MissingDestinationAndFailedRecovery_PreservesCompleteSibling(bool competingWriter)
    {
        SeedAutosaves(out var permit);
        files.ReplaceError = 1176;
        files.FailuresLeft = 1;
        files.DisplaceDestination = true;
        files.Failure = competingWriter ? "compete" : "move";
        var error = Assert.Throws<IOException>(() => autosave.SaveAtHumanTurnStart(permit, 3, true, () => "three"));
        Assert.That(error.HResult & 0xffff, Is.EqualTo(1176));
        var path = Path.Combine(directory, HumanTurnAutosave.Filename);
        if (competingWriter) Assert.That(File.ReadAllText(path), Is.EqualTo("other publisher"));
        else Assert.That(File.Exists(path), Is.False);
        var siblings = Directory.GetFiles(directory, "*.tmp");
        Assert.That(siblings, Has.Length.EqualTo(1));
        var pair = JObject.Parse(File.ReadAllText(siblings[0]));
        Assert.That((string)pair["Latest"]["SnapshotJson"], Is.EqualTo("three"));
        Assert.That((string)pair["Prior"]["SnapshotJson"], Is.EqualTo("two"));
    }

    [Test]
    [Platform("Win")]
    public void Autosave_WindowsReaderBlockingDelete_KeepsBothTurnsAndAllowsRetry()
    {
        SeedAutosaves(out var permit);
        var path = Path.Combine(directory, HumanTurnAutosave.Filename);
        var before = File.ReadAllBytes(path);
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var error = Assert.Throws<IOException>(() => autosave.SaveAtHumanTurnStart(permit, 3, true, () => "three"));
            TestContext.Out.WriteLine($"Windows replacement HRESULT 0x{error.HResult:X8}");
            Assert.That(error.HResult & 0xffff, Is.AnyOf(32, 33, 1175));
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(before));
            AssertNoTemporaryFiles();
        }
        Assert.That(autosave.ReadGeneration(false).SnapshotJson, Is.EqualTo("two"));
        Assert.That(autosave.ReadGeneration(true).SnapshotJson, Is.EqualTo("one"));
        Assert.That(autosave.SaveAtHumanTurnStart(permit, 3, true, () => "three"), Is.True);
        Assert.That(autosave.SaveAtHumanTurnStart(permit, 3, true, () => "duplicate"), Is.False);
    }

    private void SeedAutosaves(out RecoverySavePolicy.SavePermit permit)
    {
        permit = Permit();
        autosave.SaveAtHumanTurnStart(permit, 1, true, () => "one");
        autosave.SaveAtHumanTurnStart(permit, 2, true, () => "two");
    }

    private void AssertNoTemporaryFiles() => Assert.That(Directory.GetFiles(directory, "*.tmp"), Is.Empty);

    private sealed class FaultingFiles : IAtomicSaveFileSystem
    {
        private readonly PhysicalSaveFileSystem physical = new PhysicalSaveFileSystem();
        internal string Failure;
        internal int WriteAttempts;
        internal bool DisplaceDestination;
        internal int ReplaceError;
        internal int FailuresLeft;

        public bool Exists(string path) => physical.Exists(path);
        public string ReadAllText(string path) => physical.ReadAllText(path);
        public void CreateDirectory(string path) => physical.CreateDirectory(path);
        public void Delete(string path) => physical.Delete(path);

        public void WriteDurable(string path, string contents)
        {
            WriteAttempts++;
            if (Failure == "write")
            {
                File.WriteAllText(path, "injected incomplete sibling");
                throw new IOException("injected durable write failure");
            }
            physical.WriteDurable(path, contents);
        }

        public void Replace(string source, string destination)
        {
            if (FailuresLeft > 0)
            {
                FailuresLeft--;
                if (DisplaceDestination) physical.Delete(destination);
                throw new IOException("Injected Windows replacement error", unchecked((int)0x80070000) | ReplaceError);
            }
            if (Failure == "replace") throw new IOException("injected replacement failure before commit");
            physical.Replace(source, destination);
        }

        public void Move(string source, string destination)
        {
            if (Failure == "move") throw new IOException("injected first publication failure");
            if (Failure == "compete") File.WriteAllText(destination, "other publisher");
            physical.Move(source, destination);
        }
    }
}
