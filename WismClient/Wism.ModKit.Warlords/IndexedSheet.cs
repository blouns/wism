using System;
using System.IO;

namespace Wism.ModKit.Warlords
{
    /// <summary>One four-plane indexed image. Only the verified single-sheet layout is supported.</summary>
    public static class IndexedSheet
    {
        public const int Width = 640;
        public const int Height = 200;
        public const string Armies = "Earmies";
        public const string Scenery = "Escenery";

        public static string RelativePath(string name) => "Visuals/" + name + ".idx";

        public static byte[] ReadSource(string folder, string name)
        {
            var pictures = Path.Combine(folder, "PICTS");
            var file = Directory.Exists(pictures) ? WarlordsBuildCatalog.FindFile(pictures, name + ".pck") : null;
            var expected = name == Armies ? "7dfd45c0d9873220311d4ad67222e88573806c4ca1bae454a8d1ac60181b339b"
                : name == Scenery ? "49095d582ff19b322f3ae399ba828f64adaacb7357415c6f95da30d81fd18541"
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
            var expected = name == Armies ? "ed5fd75cadaefbdffe91c8d5bac94a91ebf9836cb2a8a3492ca51fad3b6f5d61"
                : name == Scenery ? "76a3a2ff103aaeaf92587d3112ca23c00e1a93cbd395d53c9ab919c2e359d548"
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
