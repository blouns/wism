using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Wism.Client.Modules.Profiles
{
    /// <summary>A named mod root found on disk.</summary>
    public sealed class ModRootEntry
    {
        public ModRootEntry(string id, string path, string displayName, string version)
        {
            Id = id;
            Path = path;
            DisplayName = displayName;
            Version = version;
        }

        public string Id { get; }
        public string Path { get; }
        public string DisplayName { get; }
        public string Version { get; }
    }

    /// <summary>
    /// Finds named mod roots (folders with a valid modroot.json) directly under a set of search folders,
    /// such as a user mods folder that an importer writes into.
    /// </summary>
    public static class ModRootCatalog
    {
        /// <summary>
        /// Lists every named root under the search folders. A folder with a missing, unreadable or invalid
        /// manifest is skipped. When two roots share an id, the first search folder wins, then the first
        /// folder name in ordinal order, so the result does not depend on directory enumeration order.
        /// </summary>
        public static IReadOnlyList<ModRootEntry> Discover(IEnumerable<string> searchFolders)
        {
            var found = new List<ModRootEntry>();
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var folder in searchFolders ?? Array.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                {
                    continue;
                }

                foreach (var candidate in Directory.GetDirectories(folder).OrderBy(d => d, StringComparer.Ordinal))
                {
                    var manifest = TryRead(candidate);
                    if (manifest == null || !ids.Add(manifest.Id.Trim()))
                    {
                        continue;
                    }

                    found.Add(new ModRootEntry(manifest.Id.Trim(), candidate, manifest.DisplayName ?? manifest.Id.Trim(), manifest.Version));
                }
            }

            return found;
        }

        /// <summary>Returns the root with this id, or null when no search folder holds it.</summary>
        public static ModRootEntry FindById(string id, IEnumerable<string> searchFolders)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                return null;
            }

            return Discover(searchFolders).FirstOrDefault(entry => string.Equals(entry.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        private static ModRootManifest TryRead(string folder)
        {
            try
            {
                var manifest = ModRootManifest.Read(folder);
                return manifest != null && manifest.SchemaVersion == 1 && ModRootManifest.IsValidId(manifest.Id?.Trim())
                    ? manifest
                    : null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is Newtonsoft.Json.JsonException)
            {
                return null;
            }
        }
    }
}
