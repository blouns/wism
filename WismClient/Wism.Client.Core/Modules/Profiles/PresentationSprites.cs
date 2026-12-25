using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace Wism.Client.Modules.Profiles
{
    /// <summary>One sprite cut from an image file that ships inside a visual pack.</summary>
    public sealed class PresentationSpriteRef
    {
        /// <summary>Stable key, "kind/id" or "kind/clan/id", such as "terrain/Grass" or "army/Sirians/LightInfantry".</summary>
        public string Key { get; set; }

        /// <summary>PNG path relative to the pack folder, with forward slashes.</summary>
        public string Image { get; set; }

        /// <summary>Region in pixels from the image's top-left corner. Null means the whole image.</summary>
        public int[] Rect { get; set; }

        public float PivotX { get; set; } = 0.5f;
        public float PivotY { get; set; } = 0.5f;
        public float PixelsPerUnit { get; set; } = 32f;
    }

    /// <summary>
    /// The optional "sprites" section of a visual pack's presentation catalog. Front ends load these
    /// images at run time in place of built-in art; anything the pack leaves out keeps the built-in art.
    /// </summary>
    public static class PresentationSprites
    {
        public static readonly string[] Kinds = { "terrain", "army", "city", "location", "portrait", "item", "flag", "ui" };

        public const string SectionName = "sprites";

        public static IReadOnlyList<PresentationSpriteRef> Parse(JObject catalog)
        {
            var list = new List<PresentationSpriteRef>();
            if (!(catalog?[SectionName] is JObject sprites))
            {
                return list;
            }

            foreach (var property in sprites.Properties().OrderBy(p => p.Name, StringComparer.Ordinal))
            {
                var value = property.Value as JObject;
                var pivot = value?["pivot"] as JArray;
                list.Add(new PresentationSpriteRef
                {
                    Key = property.Name,
                    Image = value?["image"]?.Type == JTokenType.String ? (string)value["image"] : null,
                    Rect = value?["rect"] is JArray rect ? rect.Select(v => v.Type == JTokenType.Integer ? (int)v : int.MinValue).ToArray() : null,
                    PivotX = pivot != null && pivot.Count == 2 ? Number(pivot[0], float.NaN) : 0.5f,
                    PivotY = pivot != null && pivot.Count == 2 ? Number(pivot[1], float.NaN) : 0.5f,
                    PixelsPerUnit = value?["pixelsPerUnit"] != null ? Number(value["pixelsPerUnit"], -1f) : 32f
                });
            }

            return list;
        }

        /// <summary>
        /// Checks every sprite: a known kind, an image inside the pack folder that is a real PNG, and a
        /// region inside the image. Problems are added to the report as errors.
        /// </summary>
        public static void Validate(ModKitValidationReport report, string packFolder, JObject catalog, string catalogPath)
        {
            if (catalog?[SectionName] != null && !(catalog[SectionName] is JObject))
            {
                report.Add(ModKitValidationSeverity.Error, "visual-sprites-invalid", "The sprites section must be an object keyed by sprite key.", catalogPath);
                return;
            }

            var packRoot = Path.GetFullPath(packFolder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var sizes = new Dictionary<string, (int Width, int Height)?>(StringComparer.OrdinalIgnoreCase);
            foreach (var sprite in Parse(catalog))
            {
                var kind = sprite.Key.Split('/')[0];
                var parts = sprite.Key.Split('/');
                if (!Kinds.Contains(kind) || parts.Length < 2 || parts.Length > 3 || parts.Any(string.IsNullOrWhiteSpace))
                {
                    report.Add(ModKitValidationSeverity.Error, "visual-sprite-key-invalid", $"Sprite key '{sprite.Key}' must be kind/id or kind/clan/id, with kind one of: {string.Join(", ", Kinds)}.", catalogPath);
                    continue;
                }

                if (string.IsNullOrWhiteSpace(sprite.Image) || Path.IsPathRooted(sprite.Image) || sprite.Image.Contains("..") ||
                    !sprite.Image.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                {
                    report.Add(ModKitValidationSeverity.Error, "visual-sprite-image-invalid", $"Sprite '{sprite.Key}' needs a relative .png image inside the pack.", catalogPath);
                    continue;
                }

                var imagePath = Path.GetFullPath(Path.Combine(packFolder, sprite.Image.Replace('/', Path.DirectorySeparatorChar)));
                if (!imagePath.StartsWith(packRoot, StringComparison.OrdinalIgnoreCase))
                {
                    report.Add(ModKitValidationSeverity.Error, "visual-sprite-image-invalid", $"Sprite '{sprite.Key}' image is outside the pack.", catalogPath);
                    continue;
                }

                if (!sizes.TryGetValue(imagePath, out var size))
                {
                    size = File.Exists(imagePath) ? ReadPngSize(imagePath) : null;
                    sizes[imagePath] = size;
                }

                if (size == null)
                {
                    report.Add(ModKitValidationSeverity.Error, "visual-sprite-image-missing", $"Sprite '{sprite.Key}' image '{sprite.Image}' is missing or is not a PNG.", catalogPath);
                    continue;
                }

                if (sprite.Rect != null &&
                    (sprite.Rect.Length != 4 || sprite.Rect[0] < 0 || sprite.Rect[1] < 0 || sprite.Rect[2] <= 0 || sprite.Rect[3] <= 0 ||
                     (long)sprite.Rect[0] + sprite.Rect[2] > size.Value.Width || (long)sprite.Rect[1] + sprite.Rect[3] > size.Value.Height))
                {
                    report.Add(ModKitValidationSeverity.Error, "visual-sprite-rect-invalid", $"Sprite '{sprite.Key}' rect must be [x, y, width, height] inside the {size.Value.Width}x{size.Value.Height} image.", catalogPath);
                }

                if (!(sprite.PixelsPerUnit > 0))
                {
                    report.Add(ModKitValidationSeverity.Error, "visual-sprite-ppu-invalid", $"Sprite '{sprite.Key}' pixelsPerUnit must be positive.", catalogPath);
                }

                if (!(sprite.PivotX >= 0 && sprite.PivotX <= 1 && sprite.PivotY >= 0 && sprite.PivotY <= 1))
                {
                    report.Add(ModKitValidationSeverity.Error, "visual-sprite-pivot-invalid", $"Sprite '{sprite.Key}' pivot must be two numbers from 0 to 1.", catalogPath);
                }
            }
        }

        private static float Number(JToken token, float fallback)
        {
            return token != null && (token.Type == JTokenType.Integer || token.Type == JTokenType.Float) ? (float)token : fallback;
        }

        /// <summary>Reads width and height from a PNG header, or null if the file is not a PNG.</summary>
        public static (int Width, int Height)? ReadPngSize(string path)
        {
            var header = new byte[24];
            using (var stream = File.OpenRead(path))
            {
                if (stream.Read(header, 0, header.Length) != header.Length)
                {
                    return null;
                }
            }

            var signature = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
            if (!header.Take(8).SequenceEqual(signature) || header[12] != (byte)'I' || header[13] != (byte)'H' || header[14] != (byte)'D' || header[15] != (byte)'R')
            {
                return null;
            }

            var width = (header[16] << 24) | (header[17] << 16) | (header[18] << 8) | header[19];
            var height = (header[20] << 24) | (header[21] << 16) | (header[22] << 8) | header[23];
            return width > 0 && height > 0 ? (width, height) : ((int, int)?)null;
        }
    }
}
