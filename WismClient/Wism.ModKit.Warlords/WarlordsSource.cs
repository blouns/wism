using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Wism.ModKit.Warlords
{
    public sealed class CityRecord
    {
        public int Index { get; set; }
        public int FileOffset { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public string Name { get; set; }
        public int Tier { get; set; }
        public int OwnerSlot { get; set; }
        public bool[] SlotEnabled { get; set; }
        public int[] SlotTurns { get; set; }
        public int[] SlotStrength { get; set; }
        public int[] SlotMoves { get; set; }
        public int[] SlotCost { get; set; }
        public int SpecialSpawnDirection { get; set; }
        public int Income { get; set; }
    }

    public sealed class SiteRecord
    {
        public int Index { get; set; }
        public int FileOffset { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public string Name { get; set; }
        public int KindCode { get; set; }
    }

    public sealed class ItemRecord
    {
        public int Index { get; set; }
        public int FileOffset { get; set; }
        public string Name { get; set; }
        public int BonusType { get; set; }
        public int BonusAmount { get; set; }
    }

    public sealed class MovementProfileRecord
    {
        public int ArmyType { get; set; }
        public int FileOffset { get; set; }
        public int[] ClassCosts { get; set; }
    }

    /// <summary>Reads the decoded tables of a supported Warlords build from the player's own files.</summary>
    public sealed class WarlordsSource
    {
        public const int MovementClassCount = 12;
        public const int ProductionSlotCount = 10;

        private WarlordsSource(WarlordsBuild build, byte[] image, byte[] map)
        {
            this.Build = build;
            this.Image = image;
            this.MapBytes = map;
        }

        public WarlordsBuild Build { get; }
        public byte[] Image { get; }
        public byte[] MapBytes { get; }

        public static WarlordsSource Load(WarlordsBuildIdentification identification)
        {
            if (identification == null || !identification.IsSupported)
            {
                throw new InvalidOperationException("A supported Warlords build is required.");
            }

            var packed = File.ReadAllBytes(identification.ExecutablePath);
            var image = Lzexe.IsPacked(packed) ? Lzexe.Unpack(packed) : packed;
            var build = identification.Build;
            if (!string.IsNullOrEmpty(build.UnpackedSha256))
            {
                var hash = WarlordsBuildCatalog.Sha256(image);
                if (!string.Equals(hash, build.UnpackedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"Unpacked executable hash {hash} does not match build {build.Id}.");
                }
            }

            return FromBytes(build, image, File.ReadAllBytes(identification.MapPath));
        }

        public static WarlordsSource FromBytes(WarlordsBuild build, byte[] image, byte[] map)
        {
            foreach (var table in new[] { build.Cities, build.Sites, build.Items, build.MovementProfiles, build.ProductionSlotTypes, build.StartingTreasury })
            {
                if (table != null && table.End > image.Length)
                {
                    throw new InvalidDataException($"Executable image is too short for a table at 0x{table.Offset:X}.");
                }
            }

            if (map.Length % 2 != 0 || build.MapWidth <= 0 || (map.Length / 2) % build.MapWidth != 0)
            {
                throw new InvalidDataException($"Map has {map.Length} bytes, which is not a whole number of {build.MapWidth}-word rows.");
            }

            return new WarlordsSource(build, image, map);
        }

        public int MapHeight => this.MapBytes.Length / 2 / this.Build.MapWidth;

        public int MapWord(int x, int y)
        {
            var offset = (y * this.Build.MapWidth + x) * 2;
            return this.MapBytes[offset] | (this.MapBytes[offset + 1] << 8);
        }

        public IReadOnlyList<CityRecord> ReadCities()
        {
            var table = this.Build.Cities;
            var list = new List<CityRecord>(table.Count);
            for (var i = 0; i < table.Count; i++)
            {
                var o = table.Offset + i * table.Stride;
                list.Add(new CityRecord
                {
                    Index = i,
                    FileOffset = o,
                    X = this.U16(o),
                    Y = this.U16(o + 2),
                    Name = this.FixedString(o + 4, 20),
                    Tier = this.Image[o + 0x18],
                    OwnerSlot = this.Image[o + 0x19],
                    SlotEnabled = this.Bytes(o + 0x1A, ProductionSlotCount, b => b != 0),
                    SlotTurns = this.Bytes(o + 0x24, ProductionSlotCount, b => (int)b),
                    SlotStrength = this.Bytes(o + 0x2E, ProductionSlotCount, b => (int)b),
                    SlotMoves = this.Bytes(o + 0x38, ProductionSlotCount, b => (int)b),
                    SlotCost = this.Bytes(o + 0x42, ProductionSlotCount, b => (int)b),
                    SpecialSpawnDirection = this.Image[o + 0x4F],
                    Income = this.U16(o + 0x50)
                });
            }

            return list;
        }

        /// <summary>Site records are x, y, name[20], kind, reserved: coordinates come before the name.</summary>
        public IReadOnlyList<SiteRecord> ReadSites()
        {
            var table = this.Build.Sites;
            var list = new List<SiteRecord>(table.Count);
            for (var i = 0; i < table.Count; i++)
            {
                var o = table.Offset + i * table.Stride;
                list.Add(new SiteRecord
                {
                    Index = i,
                    FileOffset = o,
                    X = this.U16(o),
                    Y = this.U16(o + 2),
                    Name = this.FixedString(o + 4, 20),
                    KindCode = this.U16(o + 24)
                });
            }

            return list;
        }

        public IReadOnlyList<ItemRecord> ReadItems()
        {
            var table = this.Build.Items;
            var list = new List<ItemRecord>(table.Count);
            for (var i = 0; i < table.Count; i++)
            {
                var o = table.Offset + i * table.Stride;
                list.Add(new ItemRecord
                {
                    Index = i,
                    FileOffset = o,
                    Name = this.FixedString(o, 20),
                    BonusType = this.Image[o + 20],
                    BonusAmount = this.Image[o + 21]
                });
            }

            return list;
        }

        public IReadOnlyList<MovementProfileRecord> ReadMovementProfiles()
        {
            var table = this.Build.MovementProfiles;
            var list = new List<MovementProfileRecord>(table.Count);
            for (var i = 0; i < table.Count; i++)
            {
                var o = table.Offset + i * table.Stride;
                var costs = new int[MovementClassCount];
                for (var c = 0; c < MovementClassCount; c++)
                {
                    costs[c] = this.U16(o + c * 2);
                }

                list.Add(new MovementProfileRecord { ArmyType = i, FileOffset = o, ClassCosts = costs });
            }

            return list;
        }

        public int[] ReadProductionSlotTypes()
        {
            var table = this.Build.ProductionSlotTypes;
            var values = new int[table.Count];
            for (var i = 0; i < table.Count; i++)
            {
                values[i] = this.U16(table.Offset + i * table.Stride);
            }

            return values;
        }

        /// <summary>Treasury words by clan slot, or null when the build has no treasury table.</summary>
        public int[] ReadStartingTreasury()
        {
            var table = this.Build.StartingTreasury;
            if (table == null)
            {
                return null;
            }

            var values = new int[table.Count];
            for (var i = 0; i < table.Count; i++)
            {
                values[i] = this.U16(table.Offset + i * table.Stride);
            }

            return values;
        }

        public IReadOnlyList<string> ReadStrings(StringListLayout layout)
        {
            var list = new List<string>(layout.Count);
            var o = layout.Offset;
            for (var i = 0; i < layout.Count; i++)
            {
                var end = Array.IndexOf(this.Image, (byte)0, o);
                if (end < 0)
                {
                    throw new InvalidDataException($"Unterminated string at 0x{o:X}.");
                }

                list.Add(Encoding.ASCII.GetString(this.Image, o, end - o));
                o = end + 1;
            }

            return list;
        }

        private int U16(int offset)
        {
            return this.Image[offset] | (this.Image[offset + 1] << 8);
        }

        private string FixedString(int offset, int length)
        {
            var end = Array.IndexOf(this.Image, (byte)0, offset, length);
            return Encoding.ASCII.GetString(this.Image, offset, (end < 0 ? offset + length : end) - offset);
        }

        private T[] Bytes<T>(int offset, int count, Func<byte, T> convert)
        {
            var values = new T[count];
            for (var i = 0; i < count; i++)
            {
                values[i] = convert(this.Image[offset + i]);
            }

            return values;
        }
    }
}
