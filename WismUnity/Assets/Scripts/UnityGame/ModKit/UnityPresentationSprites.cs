using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Wism.Client.Modules;
using Wism.Client.Modules.Profiles;

namespace Assets.Scripts.UnityGame.ModKit
{
    /// <summary>
    /// Loads sprites that the active visual packs list in their presentation catalogs, from PNG files
    /// on disk at run time. Callers ask by sprite key (for example "terrain/Grass") and fall back to
    /// built-in art when no active pack supplies one. Packs later in the active list win.
    /// </summary>
    public static class UnityPresentationSprites
    {
        static readonly Dictionary<string, Sprite> sprites = new Dictionary<string, Sprite>(StringComparer.Ordinal);
        static readonly List<Texture2D> textures = new List<Texture2D>();
        static string loadedFor;

        public static bool TryGet(string key, out Sprite sprite)
        {
            EnsureLoaded();
            return sprites.TryGetValue(key ?? string.Empty, out sprite);
        }

        /// <summary>Drops every loaded sprite. Call when the mod root or active packs change.</summary>
        public static void Reset()
        {
            foreach (var texture in textures)
            {
                if (texture != null)
                {
                    UnityEngine.Object.Destroy(texture);
                }
            }

            foreach (var sprite in sprites.Values)
                if (sprite != null) UnityEngine.Object.Destroy(sprite);
            ClassicArtwork.Reset();
            textures.Clear();
            sprites.Clear();
            loadedFor = null;
        }

        internal static void EnsureLoaded()
        {
            var packIds = ModFactory.ActiveFeaturePackIds ?? new List<string>();
            var identity = ModFactory.ModPath + "|" + string.Join(",", packIds);
            if (loadedFor == identity)
            {
                return;
            }

            Reset();
            if (!string.IsNullOrEmpty(ModFactory.ModPath) &&
                ModRootManifest.ReadId(ModFactory.ModPath) == UnityModKitSelection.ClassicId &&
                Directory.Exists(Path.Combine(ModFactory.ModPath, "Visuals")))
                ClassicArtwork.Load(ModFactory.ModPath, sprites, textures);
            loadedFor = identity;
            foreach (var packId in packIds)
            {
                try
                {
                    LoadPack(ModFactory.ModPath, packId);
                }
                catch (Exception ex) when (ex is IOException || ex is JsonException || ex is UnauthorizedAccessException)
                {
                    Debug.LogWarning($"Visual pack '{packId}' sprites were not loaded: {ex.Message}");
                }
            }
        }

        static void LoadPack(string modRoot, string packId)
        {
            var packFolder = Path.Combine(modRoot, "FeaturePacks", packId);
            var manifestPath = Path.Combine(packFolder, "pack.json");
            if (!File.Exists(manifestPath))
            {
                return;
            }

            var manifest = JsonConvert.DeserializeObject<FeaturePackManifest>(File.ReadAllText(manifestPath));
            if (manifest == null || manifest.Kind != FeaturePackKind.Visual || string.IsNullOrWhiteSpace(manifest.PresentationCatalog))
            {
                return;
            }

            var catalogPath = Path.Combine(packFolder, manifest.PresentationCatalog);
            var catalog = JObject.Parse(File.ReadAllText(catalogPath));

            // Never load a catalog the Mod Kit validator would reject.
            var report = new ModKitValidationReport();
            PresentationSprites.Validate(report, packFolder, catalog, catalogPath);
            if (!report.IsValid)
            {
                Debug.LogWarning($"Visual pack '{packId}' sprites were skipped: {report.Issues.Count} validation issue(s).");
                return;
            }

            var sheets = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in PresentationSprites.Parse(catalog))
            {
                if (!sheets.TryGetValue(entry.Image, out var texture))
                {
                    texture = new Texture2D(2, 2, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                    var bytes = File.ReadAllBytes(Path.Combine(packFolder, entry.Image.Replace('/', Path.DirectorySeparatorChar)));
                    if (!texture.LoadImage(bytes, true))
                    {
                        UnityEngine.Object.Destroy(texture);
                        Debug.LogWarning($"Visual pack '{packId}' image '{entry.Image}' could not be decoded.");
                        sheets[entry.Image] = null;
                        continue;
                    }

                    textures.Add(texture);
                    sheets[entry.Image] = texture;
                }

                if (texture == null)
                {
                    continue;
                }

                // Catalog rects count from the image's top-left; Unity textures count from the bottom-left.
                var rect = entry.Rect == null
                    ? new Rect(0, 0, texture.width, texture.height)
                    : new Rect(entry.Rect[0], texture.height - entry.Rect[1] - entry.Rect[3], entry.Rect[2], entry.Rect[3]);
                var sprite = Sprite.Create(texture, rect, new Vector2(entry.PivotX, entry.PivotY), entry.PixelsPerUnit);
                sprite.name = entry.Key;
                sprites[entry.Key] = sprite;
            }
        }
    }
}
