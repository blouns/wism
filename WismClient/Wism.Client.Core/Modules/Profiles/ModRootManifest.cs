using System;
using System.IO;
using Newtonsoft.Json;

namespace Wism.Client.Modules.Profiles
{
    /// <summary>
    /// Optional <c>modroot.json</c> at the top of a mod root. It names the root so that saves can
    /// tell imported or third-party content apart from the bundled base content.
    /// </summary>
    public sealed class ModRootManifest
    {
        public const string FileName = "modroot.json";

        public int SchemaVersion { get; set; } = 1;

        public string Id { get; set; }

        public string Version { get; set; }

        public string DisplayName { get; set; }

        /// <summary>Free-form description of where the content came from, such as an importer name.</summary>
        public string Source { get; set; }

        public static ModRootManifest Read(string modRoot)
        {
            if (string.IsNullOrWhiteSpace(modRoot))
            {
                return null;
            }

            var path = Path.Combine(modRoot, FileName);
            if (!File.Exists(path))
            {
                return null;
            }

            return JsonConvert.DeserializeObject<ModRootManifest>(File.ReadAllText(path));
        }

        /// <summary>Returns the root id, or null when the root has no manifest or no id.</summary>
        public static string ReadId(string modRoot)
        {
            var id = Read(modRoot)?.Id;
            return string.IsNullOrWhiteSpace(id) ? null : id.Trim();
        }

        public static bool IsValidId(string id)
        {
            if (string.IsNullOrWhiteSpace(id) || id.Length > 64 || id == "." || id == "..")
            {
                return false;
            }

            foreach (var c in id)
            {
                if (!(char.IsLetterOrDigit(c) && c < 128) && c != '-' && c != '_' && c != '.')
                {
                    return false;
                }
            }

            return true;
        }
    }
}
