using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Assets.Tests.PlayMode
{
    public static class TestSceneBuildManager
    {

        /// Add all scenes to the build settings that are in the test scene folder.
        public static void AddTestScenesToBuildSettings(string testSceneFolder)
        {
#if UNITY_EDITOR
            var existing = EditorBuildSettings.scenes;
            var paths = new HashSet<string>(existing.Select(scene => scene.path));
            var scenes = new List<EditorBuildSettingsScene>();
            var guids = AssetDatabase.FindAssets("t:Scene", new[] { testSceneFolder });
            if (guids != null)
            {
                foreach (string guid in guids)
                {
                    var path = AssetDatabase.GUIDToAssetPath(guid);
                    if (!string.IsNullOrEmpty(path) && File.Exists(path) && paths.Add(path))
                    {
                        var scene = new EditorBuildSettingsScene(path, true);
                        scenes.Add(scene);
                    }
                }
            }

            Debug.Log("Adding test scenes to build settings:\n" + string.Join("\n", scenes.Select(scene => scene.path)));
            if (scenes.Count == 0) return;
            // The test runner can reload assemblies between setup and cleanup.
            var key = "Wism.AddedScenes:" + testSceneFolder;
            var prior = SessionState.GetString(key, "");
            SessionState.SetString(key, prior + string.Join("\n", scenes.Select(s => s.path)) + "\n");
            EditorBuildSettings.scenes = existing.Concat(scenes).ToArray();
#endif
        }

        /// Remove only scenes added by this test session.
        public static void RemoveTestScenesFromBuildSettings(string testSceneFolder)
        {
#if UNITY_EDITOR
            var key = "Wism.AddedScenes:" + testSceneFolder;
            var added = SessionState.GetString(key, "");
            if (added.Length == 0) return;
            var paths = new HashSet<string>(added.Split('\n'));
            paths.Remove("");
            EditorBuildSettings.scenes = EditorBuildSettings.scenes
                .Where(scene => !paths.Contains(scene.path)).ToArray();
            SessionState.EraseString(key);
#endif
        }
    }
}
