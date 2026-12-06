#if UNITY_EDITOR
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using UnityEditor;
using UnityEditor.Analytics;
using UnityEditor.Build.Reporting;

namespace BuildScripts
{
    public static class DiagnosticBuilder
    {
        public static void Build()
        {
            BuildPlayer(BuildOptions.Development);
        }

        public static void BuildWindowsBeta()
        {
            BuildPlayer(BuildOptions.None, true);
        }

        private static string[] DistributionScenes() => new[]
        {
            "Assets/Scenes/SplashScreen.unity",
            "Assets/Scenes/GameSetup.unity",
            "Assets/Scenes/Illuria.unity"
        };

        private static void AssertDistributionSettings()
        {
            if (PlayerSettings.bundleVersion != "0.9.0-beta.1" ||
                AnalyticsSettings.enabled || AnalyticsSettings.initializeOnStartup)
                throw new InvalidOperationException("Windows distribution requires version 0.9.0-beta.1 and Analytics disabled.");
            // Check the serialized opt-outs as well; preserve the cloud project linkage.
            if (File.ReadAllLines("ProjectSettings/ProjectSettings.asset")
                    .Count(line => line == "  submitAnalytics: 0") != 1 ||
                File.ReadAllLines("ProjectSettings/UnityConnectSettings.asset")
                    .Count(line => line == "  m_Enabled: 0") != 1)
                throw new InvalidOperationException("Windows distribution requires analytics submission and Unity Connect disabled.");
        }

        private static void BuildPlayer(BuildOptions options, bool illuriaOnly = false)
        {
            if (illuriaOnly) AssertDistributionSettings();
            var args = Environment.GetCommandLineArgs();
            var index = Array.IndexOf(args, "-wism-build-output");
            if (index < 0 || index + 1 >= args.Length) throw new ArgumentException("-wism-build-output is required.");
            var directory = Path.GetFullPath(args[index + 1]);
            if (Directory.Exists(directory)) throw new IOException("Build output must be a new directory.");
            Directory.CreateDirectory(directory);
            var scenes = illuriaOnly ? DistributionScenes() :
                EditorBuildSettings.scenes.Where(scene => scene.enabled).Select(scene => scene.path).ToArray();
            if (scenes.Any(scene => !File.Exists(scene))) throw new FileNotFoundException("Required build scene absent.");
            var sceneHashes = illuriaOnly ? scenes.Select(HashScene).ToArray() : null;
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions {
                scenes = scenes,
                locationPathName = Path.Combine(directory, "WISM.exe"),
                target = BuildTarget.StandaloneWindows64,
                options = options
            });
            if (report.summary.result != BuildResult.Succeeded) throw new Exception("Windows player build failed: " + report.summary.result);
            UnityEngine.Debug.Log("Windows player build options: " + options);
            // The runtime mod resolver uses the same neutral relative layout as the editor.
            var source = Path.GetFullPath("Assets/Plugins/WismClient/Mods");
            if (illuriaOnly)
            {
                Wism.Client.Data.IlluriaDistributionContent.CopyTo(source,
                    Path.Combine(directory, "Assets/Plugins/WismClient/Mods"));
                if (!sceneHashes.SequenceEqual(scenes.Select(HashScene)))
                    throw new IOException("Build scene inputs changed during the build.");
                AssertDistributionSettings();
                var receipt = new
                {
                    schemaVersion = 1,
                    applicationVersion = PlayerSettings.bundleVersion,
                    analyticsEnabled = AnalyticsSettings.enabled,
                    analyticsInitializeOnStartup = AnalyticsSettings.initializeOnStartup,
                    buildResult = report.summary.result.ToString(),
                    buildGuid = report.summary.guid.ToString(),
                    target = BuildTarget.StandaloneWindows64.ToString(),
                    buildOptions = options.ToString(),
                    sceneCount = scenes.Length,
                    sceneCountEvidence = "BuildPlayerOptions.scenes; not an independent built-player scene count",
                    scenes = scenes.Select((path, i) => new { path, sha256 = sceneHashes[i] }).ToArray(),
                    contentFingerprint = Wism.Client.Data.SupportedSaveCompatibility.IlluriaOnlyFingerprint
                };
                File.WriteAllText(Path.Combine(directory, "build-scenes.json"),
                    JsonConvert.SerializeObject(receipt, Formatting.Indented) + "\n", new UTF8Encoding(false));
                return;
            }
            foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories).Where(p => !p.EndsWith(".meta")))
            {
                var destination = Path.Combine(directory, "Assets/Plugins/WismClient/Mods", file.Substring(source.Length + 1));
                Directory.CreateDirectory(Path.GetDirectoryName(destination));
                File.Copy(file, destination);
            }
        }

        private static string HashScene(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }
    }
}
#endif
