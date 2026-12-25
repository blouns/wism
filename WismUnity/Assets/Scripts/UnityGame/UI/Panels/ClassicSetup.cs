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
    private bool cancel;

    public void Open()
    {
        foreach (var canvas in FindObjectsByType<Canvas>(FindObjectsSortMode.None))
            canvas.enabled = false;
        installed = ModRootCatalog.FindById(UnityModKitSelection.ClassicId,
            new[] { UnityModKitSelection.UserModsFolder }) != null;
    }

    private void OnGUI()
    {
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
            UnityModKitSelection.ActivateClassic();
            SceneManager.LoadScene(SceneManager.GetActiveScene().name);
        }
        catch (Exception error) { status = error.Message; }
    }

    private async void Import()
    {
        if (busy) return;
        if (string.IsNullOrWhiteSpace(folder)) { status = "Enter your installation folder first."; return; }
        busy = true;
        cancel = false;
        status = "Checking installation and building the local pack…";
        var input = folder.Trim().Trim('"');
        var root = UnityModKitSelection.UserModsFolder;
        try
        {
            await Task.Run(() => Install(input, root, () => cancel));
            if (this == null) return;
            installed = true;
            status = "Classic is ready. Choose Use installed Classic pack to continue.";
        }
        catch (OperationCanceledException) { status = "Import cancelled. Your existing pack is unchanged."; }
        catch (Exception error) { status = error.Message; }
        finally { busy = false; }
    }

    public static void Install(string source, string mods, Func<bool> cancelled)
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
