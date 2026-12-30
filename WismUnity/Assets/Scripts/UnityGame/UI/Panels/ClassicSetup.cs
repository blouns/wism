using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Assets.Scripts.UnityGame.ModKit;
using UnityEngine;
using UnityEngine.SceneManagement;
using Wism.Client.Modules.Profiles;
using Wism.Client.Modules.Worlds;
using Wism.ModKit.Warlords;

public sealed class ClassicSetup : MonoBehaviour
{
    private string folder = "";
    private string status = "";
    private bool busy;
    private bool installed;
    private volatile bool cancel;
    private bool automatic;

    // Windows previews use distinct save profiles. Share only the last verified
    // source directory, never a pack, player preference or save between profiles.
    private static string SourceRecord()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return string.IsNullOrEmpty(local) ? null : Path.Combine(local, "WISM", "Classic", "installation.txt");
    }

    private static string PreviousSource()
    {
        if (Application.platform != RuntimePlatform.WindowsPlayer) return null;
        try
        {
            var file = SourceRecord();
            if (file == null || !File.Exists(file) || new FileInfo(file).Length > 4096) return null;
            var source = File.ReadAllText(file).Trim();
            if (source.Length < 3 || !char.IsLetter(source[0]) || source[1] != ':' ||
                source[2] != Path.DirectorySeparatorChar) return null;
            return Directory.Exists(source) ? source : null;
        }
        catch (Exception) { return null; }
    }

    private static void RememberSource(string input)
    {
        if (Application.platform != RuntimePlatform.WindowsPlayer) return;
        try
        {
            var file = SourceRecord();
            if (file == null) return;
            var source = Path.GetFullPath(input);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            var temp = file + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temp, source);
                if (File.Exists(file)) File.Replace(temp, file, null);
                else File.Move(temp, file);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        catch (Exception)
        {
            // A read-only settings folder must not invalidate a successful import.
            Debug.LogWarning("Could not remember the Classic installation folder.");
        }
    }

    public void Open()
    {
        foreach (var canvas in FindObjectsByType<Canvas>(FindObjectsSortMode.None))
            canvas.enabled = false;
        installed = ModRootCatalog.FindById(UnityModKitSelection.ClassicId,
            new[] { UnityModKitSelection.UserModsFolder }) != null;

        if (Environment.GetCommandLineArgs().Contains("-wismImport", StringComparer.OrdinalIgnoreCase))
            return;
        if (installed)
        {
            Continue();
            return;
        }

        var target = Path.Combine(UnityModKitSelection.UserModsFolder, UnityModKitSelection.ClassicId);
        if (Directory.Exists(target) || File.Exists(target)) return;
        var known = PreviousSource();
        if (known == null) return;
        folder = known;
        Import(true);
    }

    private void OnGUI()
    {
        if (automatic)
        {
            GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.blackTexture);
            var message = busy ? "Preparing your Classic campaign..." : "Opening Classic...";
            var panel = new Rect((Screen.width - 340) / 2, (Screen.height - 72) / 2, 340, 72);
            GUI.Box(panel, GUIContent.none);
            GUI.Label(panel, message, new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 18
            });
            return;
        }
        float width = Mathf.Min(620, Screen.width - 32);
        var box = new Rect((Screen.width - width) / 2, Mathf.Max(12, (Screen.height - 326) / 2), width, 326);
        GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.blackTexture);
        GUILayout.BeginArea(box, GUI.skin.box);
        GUILayout.Space(14);
        GUILayout.Label("WISM   /   Classic", new GUIStyle(GUI.skin.label) { fontSize = 24, alignment = TextAnchor.MiddleCenter });
        GUILayout.Space(12);
        GUILayout.Label("Enter the folder containing Warlords.exe and Illuria.map. Your installation stays unchanged.",
            new GUIStyle(GUI.skin.label) { wordWrap = true });
        GUI.enabled = !busy;
        GUI.SetNextControlName("InstallFolder");
        folder = GUILayout.TextField(folder, 1024, GUILayout.Height(32));
        if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Return && !busy)
        {
            Event.current.Use();
            if (installed && string.IsNullOrWhiteSpace(folder)) Continue(); else Import();
        }
        GUILayout.Space(8);
        if (GUILayout.Button("Verify and import", GUILayout.Height(34))) Import();
        if (installed && GUILayout.Button("Use installed Classic pack", GUILayout.Height(34))) Continue();
        GUI.enabled = true;
        if (busy && GUILayout.Button("Cancel import", GUILayout.Height(30))) cancel = true;
        GUILayout.Label(status, new GUIStyle(GUI.skin.label) { wordWrap = true, richText = false });
        GUILayout.EndArea();
    }

    private void Continue()
    {
        try
        {
            automatic = true;
            UnityModKitSelection.ActivateClassic();
            SceneManager.LoadScene(SceneManager.GetActiveScene().name);
        }
        catch (Exception error) { automatic = false; status = error.Message; }
    }

    private async void Import(bool reuse = false)
    {
        if (busy) return;
        if (string.IsNullOrWhiteSpace(folder)) { status = "Enter your installation folder first."; return; }
        automatic = reuse;
        busy = true;
        cancel = false;
        status = "Checking installation and building the local pack...";
        var input = folder.Trim().Trim('"');
        var root = UnityModKitSelection.UserModsFolder;
        try
        {
            await Task.Run(() => Install(input, root, () => cancel, !reuse));
            if (this == null) return;
            installed = true;
            if (!reuse) RememberSource(input);
            if (reuse)
            {
                Continue();
                return;
            }
            status = "Classic is ready. Choose Use installed Classic pack to continue.";
        }
        catch (OperationCanceledException) { status = "Import cancelled. Your existing pack is unchanged."; }
        catch (Exception error) { status = error.Message; }
        finally { busy = false; if (!installed) automatic = false; }
    }

    public static void Install(string source, string mods, Func<bool> cancelled)
    {
        Install(source, mods, cancelled, true);
    }

    private static void Install(string source, string mods, Func<bool> cancelled, bool replace)
    {
        var id = UnityModKitSelection.ClassicId;
        var parent = Path.GetDirectoryName(Path.GetFullPath(mods));
        var stage = Path.Combine(parent, "Import-" + Guid.NewGuid().ToString("N"));
        var target = Path.Combine(mods, id);
        var backup = Path.Combine(parent, "Previous-" + Guid.NewGuid().ToString("N"));
        if (cancelled()) throw new OperationCanceledException();
        try
        {
            var result = WarlordsModImporter.Import(new WarlordsImportOptions { SourceFolder = source, OutputFolder = stage });
            if (!result.Succeeded) throw new InvalidDataException(string.Join(" ", result.Errors));
            if (!ModKitValidator.ValidateModRoot(stage).IsValid ||
                !WorldKitValidator.ValidateModRoot(stage, result.WorldId).IsValid ||
                !ModKitSelectionService.VerifySelection(stage, result.ProfileId, Array.Empty<string>(), result.WorldId).IsLoadable)
                throw new InvalidDataException("Content validation failed. Select a supported, unmodified installation.");
            if (cancelled()) throw new OperationCanceledException();
            Directory.CreateDirectory(mods);
            if (Directory.Exists(target))
            {
                if (!replace) throw new IOException("An installed pack appeared. Reopen Classic to verify it.");
                if (ModRootManifest.ReadId(target) != id)
                    throw new IOException("The installation folder contains unrelated data. It has been preserved.");
                Directory.Move(target, backup);
            }
            try { Directory.Move(stage, target); }
            catch
            {
                if (Directory.Exists(backup) && !Directory.Exists(target)) Directory.Move(backup, target);
                throw;
            }
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
        }
    }
}
