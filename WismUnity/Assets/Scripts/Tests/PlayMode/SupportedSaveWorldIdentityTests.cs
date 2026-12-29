using System;
using System.Collections;
using System.IO;
using System.Reflection;
using Assets.Scripts;
using Assets.Scripts.Managers;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Wism.Client.Core;
using Wism.Client.Data;
using Wism.Client.Modules;

public sealed partial class ArmyUiInputTests
{
    private const string ConflictingWorldMessage = "This save names two different worlds";
    private const string MissingCoreWorldMessage = "does not name its core world";

    [UnityTest]
    public IEnumerator SupportedSave_ConflictingWorldNamesRefusedBeforeAnyMutation()
    {
        yield return AssertWorldIdentityLoadRefused("WISM2.SAV",
            document => document["WorldName"] = "Illuria",
            typeof(SaveCompatibilityException), ConflictingWorldMessage);
    }

    // Envelope-only identity (core World.Name absent) is an explicitly unsupported shape: core load
    // builds the map and locations from the core name, so preflight refuses rather than reconstructs it.
    [UnityTest]
    public IEnumerator SupportedSave_EnvelopeOnlyWorldNameRefusedBeforeAnyMutation()
    {
        yield return AssertWorldIdentityLoadRefused("WISM5.SAV",
            document =>
            {
                Assert.That((string)document["WorldName"], Is.EqualTo("TestWorld"));
                ((JObject)document["WismGameEntity"]["World"]).Remove("Name");
            },
            typeof(InvalidDataException), MissingCoreWorldMessage);
    }

    private IEnumerator AssertWorldIdentityLoadRefused(string fileName, Action<JObject> corrupt,
        Type expectedError, string expectedMessage)
    {
        var directory = WorldIdentitySaveDirectory();
        var previousDirectory = PersistanceManager.SaveDirectory;
        var previousSnapshot = PersistanceManager.GetLastSnapshot();
        try
        {
            PersistanceManager.SaveDirectory = directory;
            yield return WaitForRealSavePermit();
            PersistanceManager.Save("WISM1.SAV", "World identity fixture", unity);
            var document = SaveEnvelope.Open(File.ReadAllText(Path.Combine(directory, "WISM1.SAV")));
            Assert.That((string)document["WismGameEntity"]["World"]["Name"], Is.EqualTo("TestWorld"));
            corrupt(document);
            var path = Path.Combine(directory, fileName);
            File.WriteAllText(path, SaveEnvelope.Seal(document.ToString(Formatting.None), "World identity fixture"));
            var original = File.ReadAllBytes(path);

            var game = Game.Current;
            var world = World.Current;
            var player = game.GetCurrentPlayer();
            int turn = player.Turn;
            var lastCommand = manager.ControllerProvider.CommandController.GetLastCommand()?.Id;
            var snapshot = PersistanceManager.GetLastSnapshot();
            var modPath = ModFactory.ModPath;
            var worldPath = ModFactory.WorldPath;
            var managerWorld = manager.WorldName;
            var managerModPath = manager.ModPath;
            var factoryWorld = unity.GetComponent<UnityGameFactory>().WorldName;
            var scene = SceneManager.GetActiveScene().path;

            var parsed = (Assets.Scripts.Persistance.Entities.UnityGameEntity)typeof(PersistanceManager)
                .GetMethod("ReadEntities", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { path, unity });
            var preflight = AssertRefused(() => typeof(GameManager)
                .GetMethod("PreflightLoadSnapshot", BindingFlags.Static | BindingFlags.NonPublic, null,
                    new[] { typeof(Assets.Scripts.Persistance.Entities.UnityGameEntity) }, null)
                .Invoke(null, new object[] { parsed }), expectedError);
            var load = AssertRefused(() => typeof(GameManager)
                .GetMethod("LoadGame", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(manager, new object[] { path }), expectedError);
            Assert.That(preflight.Message, Does.Contain(expectedMessage));
            Assert.That(load.Message, Does.Contain(expectedMessage));
            yield return null;

            Assert.That(Game.Current, Is.SameAs(game));
            Assert.That(World.Current, Is.SameAs(world));
            Assert.That(Game.Current.GetCurrentPlayer(), Is.SameAs(player));
            Assert.That(player.Turn, Is.EqualTo(turn));
            Assert.That(manager.ControllerProvider.CommandController.GetLastCommand()?.Id, Is.EqualTo(lastCommand));
            Assert.That(PersistanceManager.GetLastSnapshot(), Is.SameAs(snapshot));
            Assert.That(ModFactory.ModPath, Is.EqualTo(modPath));
            Assert.That(ModFactory.WorldPath, Is.EqualTo(worldPath));
            Assert.That(manager.WorldName, Is.EqualTo(managerWorld));
            Assert.That(manager.ModPath, Is.EqualTo(managerModPath));
            Assert.That(unity.GetComponent<UnityGameFactory>().WorldName, Is.EqualTo(factoryWorld));
            Assert.That(World.Current.Name, Is.EqualTo("TestWorld"));
            Assert.That(SceneManager.GetActiveScene().path, Is.EqualTo(scene));
            Assert.That(HasPendingWorldLoad(), Is.False);
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(original), "A refused load must not rewrite the save.");
        }
        finally
        {
            RestoreWorldIdentityContext(previousDirectory, previousSnapshot);
        }
    }

    [UnityTest]
    public IEnumerator SupportedSave_LegacyMissingEnvelopeWorldUsesCoreWorldAndResavesBothNames()
    {
        var directory = WorldIdentitySaveDirectory();
        var previousDirectory = PersistanceManager.SaveDirectory;
        var previousSnapshot = PersistanceManager.GetLastSnapshot();
        try
        {
            PersistanceManager.SaveDirectory = directory;
            yield return WaitForRealSavePermit();
            PersistanceManager.Save("WISM1.SAV", "World identity fixture", unity);
            var document = SaveEnvelope.Open(File.ReadAllText(Path.Combine(directory, "WISM1.SAV")));
            Assert.That(document.Remove("WorldName"), Is.True);
            var path = Path.Combine(directory, "WISM3.SAV");
            File.WriteAllText(path, SaveEnvelope.Seal(document.ToString(Formatting.None), "World identity fixture"));
            var original = File.ReadAllBytes(path);

            var previousGame = Game.Current;
            typeof(GameManager).GetMethod("LoadGame", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(manager, new object[] { path });
            yield return WaitFor(() => !ReferenceEquals(Game.Current, previousGame) && !HasPendingWorldLoad(),
                () => "legacy world-name load did not complete");
            Assert.That(World.Current.Name, Is.EqualTo("TestWorld"));
            Assert.That(manager.WorldName, Is.EqualTo("TestWorld"));
            Assert.That(unity.GetComponent<UnityGameFactory>().WorldName, Is.EqualTo("TestWorld"));

            yield return WaitForRealSavePermit();
            PersistanceManager.Save("WISM4.SAV", "World identity resave", unity);
            var resaved = SaveEnvelope.Open(File.ReadAllText(Path.Combine(directory, "WISM4.SAV")));
            Assert.That((string)resaved["WorldName"], Is.EqualTo("TestWorld"));
            Assert.That((string)resaved["WismGameEntity"]["World"]["Name"], Is.EqualTo("TestWorld"));
            Assert.That(File.ReadAllBytes(path), Is.EqualTo(original), "Loading a legacy save must not rewrite it.");
        }
        finally
        {
            RestoreWorldIdentityContext(previousDirectory, previousSnapshot);
        }
    }

    // Waits for the execution owner's real committed-human-idle permit; tests never attest one themselves.
    private IEnumerator WaitForRealSavePermit()
    {
        yield return WaitFor(() => unity.HasCurrentSavePermit(),
            () => "no real save permit: halted=" + unity.IsExecutionHalted +
                ";faulted=" + PersistanceManager.SaveAuthorization.IsFaulted);
    }

    private bool HasPendingWorldLoad()
    {
        return (bool)typeof(GameManager).GetProperty("HasPendingLoad", BindingFlags.Instance | BindingFlags.NonPublic)
            .GetValue(manager);
    }

    private static string WorldIdentitySaveDirectory()
    {
        // Per-test temp directory, retained as evidence; never the user's save folder.
        return Path.GetFullPath(Path.Combine(Path.GetTempPath(), "WismPlayModeSaves",
            "WorldIdentity-" + Guid.NewGuid().ToString("N")));
    }

    private static void RestoreWorldIdentityContext(string previousDirectory,
        Assets.Scripts.Persistance.Entities.UnityGameEntity previousSnapshot)
    {
        PersistanceManager.SaveDirectory = previousDirectory;
        typeof(PersistanceManager).GetMethod("SetLastSnapshot", BindingFlags.Static | BindingFlags.NonPublic)
            .Invoke(null, new object[] { previousSnapshot });
    }

    private static Exception AssertRefused(Action action, Type expectedError)
    {
        var error = Assert.Throws<TargetInvocationException>(() => action());
        Assert.That(error.InnerException, Is.TypeOf(expectedError));
        return error.InnerException;
    }
}

public sealed class SavedMapContentTests
{
    [TestCase("base", "map", null, "base", "map", "", true)]
    [TestCase(@"Assets\Mods", "map", null, "Assets/Mods", "map", null, true)]
    [TestCase("pack", "map", "a,b", "pack", "map", "a,b", true)]
    [TestCase("base", "map", null, "pack", "map", null, false)]
    [TestCase("pack", "map", null, "base", "map", null, false)]
    [TestCase("pack", "map", null, "other", "map", null, false)]
    [TestCase("pack", "map", null, "pack", "other", null, false)]
    [TestCase("pack", "map", "a,b", "pack", "map", "b,a", false)]
    [TestCase("pack", "map", "a", "pack", "map", null, false)]
    public void ReusePaintedMapOnlyForMatchingContent(string root, string world, string packs,
        string savedRoot, string savedWorld, string savedPacks, bool reuse)
    {
        string[] Parse(string value) => value == null ? null : value.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
        var method = typeof(GameManager).GetMethod("SameMapContent", BindingFlags.NonPublic | BindingFlags.Static);
        Assert.That(method, Is.Not.Null);
        var actual = method.Invoke(null, new object[] { root, world, Parse(packs), savedRoot, savedWorld, Parse(savedPacks) });
        Assert.That(actual, Is.EqualTo(reuse));
    }
}
