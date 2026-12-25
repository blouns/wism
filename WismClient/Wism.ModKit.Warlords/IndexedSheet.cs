using System;
using System.IO;

namespace Wism.ModKit.Warlords
{
    /// <summary>One four-plane indexed image. Only the verified single-sheet layout is supported.</summary>
    public static class IndexedSheet
    {
        public const int Width = 640;
        public const int Height = 200;
        public const string Armies = "Armies";
        public const string Scenery = "Scenery";

        public static string RelativePath(string name) => "Visuals/" + name + ".idx";

        public static byte[] ReadSource(string folder, string name)
        {
            var pictures = Path.Combine(folder, "PICTS");
            var file = Directory.Exists(pictures) ? WarlordsBuildCatalog.FindFile(pictures, name + ".pck") : null;
            var expected = name == Armies ? "cc8d9f3ea335b196c179ba02266aede387198a99f33691e081f537b1b8d5f378"
                : name == Scenery ? "bdf25823c200f78b80c98ea8e2e14eb82d1ca7c3eed3a0e05bee9c467acac47a"
                : throw new ArgumentException("Unknown sheet.");
            if (file == null || new FileInfo(file).Length > 262144)
                throw new InvalidDataException($"Restore PICTS/{name}.pck from the supported installation.");
            var data = File.ReadAllBytes(file);
            if (WarlordsBuildCatalog.Sha256(data) != expected)
                throw new InvalidDataException($"Unexpected PICTS/{name}.pck. Restore the matching installation.");
            var pixels = Decode(data, Width, Height);
            Verify(name, pixels);
            return pixels;
        }

        public static void Verify(string name, byte[] pixels)
        {
            var expected = name == Armies ? "b8b81d75b6b753b6f944298a1877bebd3e19677e42d271024d81bccb71194945"
                : name == Scenery ? "b2a2838c314766b6956a2a8291ba883eecd39d5786112bbd05eb5103caf55941"
                : throw new ArgumentException("Unknown sheet.");
            if (pixels.Length != Width * Height || WarlordsBuildCatalog.Sha256(pixels) != expected)
                throw new InvalidDataException($"The {name} artwork has changed. Verify and import again.");
        }

        public static byte[] Decode(byte[] data, int width, int height)
        {
            if (width <= 0 || width > Width || width % 8 != 0 || height <= 0 || height > Height ||
                data.Length < 6 || data[2] + 256 * data[3] != width || data[4] + 256 * data[5] != height)
                throw new InvalidDataException("Unexpected sheet dimensions.");
            var offset = 6;
            int Next() => offset < data.Length ? data[offset++] : throw new InvalidDataException("Truncated sheet.");
            var result = new byte[width * height];
            var plane = new byte[result.Length / 8];
            for (var bit = 0; bit < 4; bit++)
            {
                var pos = 0;
                while (pos < plane.Length)
                {
                    var token = Next();
                    var distance = token < 128 ? 0 : 65536 - (token * 256 + Next());
                    var length = (distance == 0 ? token : Next()) + 1;
                    if (distance > pos || length > plane.Length - pos)
                        throw new InvalidDataException("Invalid sheet plane run.");
                    for (var i = 0; i < length; i++, pos++)
                        plane[pos] = distance == 0 ? (byte)Next() : plane[pos - distance];
                }
                for (var i = 0; i < result.Length; i++)
                    if ((plane[i / 8] & (128 >> (i % 8))) != 0) result[i] |= (byte)(1 << bit);
            }
            if (offset != data.Length) throw new InvalidDataException("Unexpected trailing sheet data.");
            return result;
        }
    }
}
