using System;
using System.IO;
using System.Reflection;
using Assets.Scripts.Managers;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

/// <summary>
/// Assembly-wide save isolation for PlayMode tests. Turn-start autosaves run in every fixture that
/// reaches a human turn, so all test saves go to a fresh directory under the temporary path.
/// Activation is idempotent and happens at the earlier of:
///  - BeforeSceneLoad, only when the editor was started with -runTests (covers scene startup before
///    NUnit begins, which the framework delays by two frames), and
///  - this SetUpFixture's OneTimeSetUp (covers Test Runner window runs; normal Editor play is untouched).
/// The redirect is set before any fallible directory creation, so an IO failure leaves saves pointed
/// at the missing temp path rather than the player's folder. Final teardown disables and destroys the
/// gameplay managers while the redirect is still active, and restores the original override only
/// after no manager survives; otherwise the redirect stays and teardown fails visibly.
/// Files under IsolatedRoot are retained as evidence. Global namespace so NUnit applies it assembly-wide.
/// </summary>
[SetUpFixture]
public sealed class PlayModeSaveIsolation
{
    private static readonly FieldInfo SaveDirectoryField =
        typeof(PersistanceManager).GetField("saveDirectory", BindingFlags.Static | BindingFlags.NonPublic);
    private static readonly object Gate = new object();
    private static bool active;
    private static string originalOverride;

    public static string IsolatedRoot { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void IsolateBeforeSceneLoadForTestRuns()
    {
        if (Array.Exists(Environment.GetCommandLineArgs(),
                arg => string.Equals(arg, "-runTests", StringComparison.OrdinalIgnoreCase)))
            EnsureIsolated();
    }

    [OneTimeSetUp]
    public void IsolateSaves() => EnsureIsolated();

    [OneTimeTearDown]
    public void RestoreSaves() => ReleaseIsolation();

    /// <summary>Activates isolation once; later calls keep the same root and the first captured override.</summary>
    public static string EnsureIsolated()
    {
        lock (Gate)
        {
            if (active) return IsolatedRoot;
            if (SaveDirectoryField == null)
                throw new InvalidOperationException("PersistanceManager.saveDirectory moved; update save isolation.");

            var root = Path.Combine(Path.GetTempPath(), "WismPlayModeSaves",
                DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            ThrowIfUserData(root);

            originalOverride = (string)SaveDirectoryField.GetValue(null);
            IsolatedRoot = Path.GetFullPath(root);
            PersistanceManager.SaveDirectory = IsolatedRoot;
            active = true;

            // Fallible only after the redirect: a failure here must never fall back to the real folder.
            Directory.CreateDirectory(IsolatedRoot);
            Debug.Log("PlayMode saves isolated to " + IsolatedRoot);
            return IsolatedRoot;
        }
    }

    /// <summary>
    /// Final teardown. Gameplay managers are disabled and destroyed while saves still target the
    /// isolated root. The original save folder is restored only after no manager survives; on any
    /// destruction failure or survivor the redirect stays on the isolated root and teardown fails.
    /// </summary>
    public static void ReleaseIsolation() => ReleaseIsolation(DestroyGameplayManagers, CountGameplayManagers);

    internal static void ReleaseIsolation(Action destroyManagers, Func<int> survivingManagers)
    {
        lock (Gate)
        {
            if (!active) return;
            Exception failure = null;
            int survivors = 0;
            try
            {
                destroyManagers();
                survivors = survivingManagers();
            }
            catch (Exception error)
            {
                failure = error;
            }

            if (failure != null || survivors > 0)
            {
                // Not proven quiescent: a surviving manager must never reach the player's save folder.
                PersistanceManager.SaveDirectory = IsolatedRoot;
                throw new InvalidOperationException(
                    (failure != null
                        ? "Gameplay manager teardown failed: " + failure.Message
                        : survivors + " gameplay manager(s) survived teardown.") +
                    " Saves remain isolated at " + IsolatedRoot + ".", failure);
            }

            // Retain IsolatedRoot on disk for evidence; the setter also drops the cached autosave.
            PersistanceManager.SaveDirectory = originalOverride;
            active = false;
        }
    }

    private static void DestroyGameplayManagers()
    {
        foreach (var manager in Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            // Managers can share a GameObject already destroyed earlier in this loop.
            if (manager == null) continue;
            if (IsGameplayManager(manager))
            {
                manager.enabled = false;
                Object.DestroyImmediate(manager.gameObject);
            }
        }
    }

    private static int CountGameplayManagers()
    {
        int count = 0;
        foreach (var manager in Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            if (manager != null && IsGameplayManager(manager)) count++;
        return count;
    }

    private static bool IsGameplayManager(MonoBehaviour manager) =>
        manager is UnityManager || manager is GameManager || manager is InputManager;

    /// <summary>Per-test subdirectory inside the isolated root.</summary>
    public static string CreateTestDirectory(string name)
    {
        string root;
        lock (Gate)
        {
            if (!active) throw new InvalidOperationException("PlayMode save isolation is not active.");
            root = IsolatedRoot;
        }
        var directory = Path.Combine(root, name + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        AssertOutsideUserData(directory);
        Directory.CreateDirectory(directory);
        return directory;
    }

    /// <summary>The directory a test should return to after overriding the save folder.</summary>
    public static string ActiveRootOrThrow()
    {
        lock (Gate)
        {
            if (!active) throw new InvalidOperationException("PlayMode save isolation is not active.");
            return IsolatedRoot;
        }
    }

    public static void AssertOutsideUserData(string directory)
    {
        Assert.That(IsUserData(directory), Is.False, "Test saves must never target the player's save folder.");
    }

    private static void ThrowIfUserData(string directory)
    {
        if (IsUserData(directory))
            throw new InvalidOperationException("Temporary save root resolves inside the player's save folder: " + directory);
    }

    private static bool IsUserData(string directory)
    {
        var full = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var user = Path.GetFullPath(Application.persistentDataPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return full.Equals(user, StringComparison.OrdinalIgnoreCase) ||
            full.StartsWith(user + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}
