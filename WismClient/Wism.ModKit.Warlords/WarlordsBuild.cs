using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace Wism.ModKit.Warlords
{
    /// <summary>A fixed-stride record table inside the unpacked executable image.</summary>
    public sealed class TableLayout
    {
        public TableLayout(int offset, int count, int stride)
        {
            this.Offset = offset;
            this.Count = count;
            this.Stride = stride;
        }

        public int Offset { get; }
        public int Count { get; }
        public int Stride { get; }
        public int End => this.Offset + this.Count * this.Stride;
    }

    /// <summary>A run of NUL-terminated strings inside the unpacked executable image.</summary>
    public sealed class StringListLayout
    {
        public StringListLayout(int offset, int count)
        {
            this.Offset = offset;
            this.Count = count;
        }

        public int Offset { get; }
        public int Count { get; }
    }

    /// <summary>
    ///     Everything the importer needs to know about one supported Warlords release.
    ///     Offsets are file offsets in the LZEXE-unpacked executable image.
    /// </summary>
    public sealed class WarlordsBuild
    {
        public string Id { get; set; }
        public string DisplayName { get; set; }
        public string ExecutableFile { get; set; }
        public string ExecutableSha256 { get; set; }
        public long ExecutableLength { get; set; }
        public string UnpackedSha256 { get; set; }
        public string WorldId { get; set; }
        public string MapFile { get; set; }
        public string MapSha256 { get; set; }
        public int MapWidth { get; set; }
        public int NeutralOwnerSlot { get; set; }
        public TableLayout Cities { get; set; }
        public TableLayout Sites { get; set; }
        public TableLayout Items { get; set; }
        public TableLayout MovementProfiles { get; set; }
        public TableLayout ProductionSlotTypes { get; set; }

        /// <summary>
        /// Optional per-clan treasury words (u16 at the start of each record), as initialized in the image,
        /// before the first turn's income credit. Null when the build has no verified treasury table.
        /// </summary>
        public TableLayout StartingTreasury { get; set; }
        public StringListLayout HeroNames { get; set; }
        public StringListLayout ArmyNames { get; set; }
        public StringListLayout ClanNames { get; set; }
    }

    public static class WarlordsBuildCatalog
    {
        /// <summary>
        ///     Builds whose table offsets are proven. Unknown builds are refused rather than guessed.
        /// </summary>
        public static IReadOnlyList<WarlordsBuild> Known { get; } = new[]
        {
            new WarlordsBuild
            {
                Id = "warlords-dos-131083",
                DisplayName = "Warlords (DOS, 131,083-byte executable)",
                ExecutableFile = "Warlords.exe",
                ExecutableSha256 = "1b8b64ccfd5de177088307c42fdc654542f3672a1512b51a80533f195dd46679",
                ExecutableLength = 131083,
                UnpackedSha256 = "be22a497d0aa87cfa158b6e08bf298967d398db2655f3bf7efead03021cfdc82",
                WorldId = "Illuria",
                MapFile = "Illuria.map",
                MapSha256 = "33c76e5653392f66280963a251199edd3119508ee622cb46940c46cea83fde0e",
                MapWidth = 109,
                NeutralOwnerSlot = 15,
                Cities = new TableLayout(0x4C232, 80, 0x64),
                Sites = new TableLayout(0x4FAC6, 40, 28),
                Items = new TableLayout(0x49D7E, 14, 0x1E),
                MovementProfiles = new TableLayout(0x4B3B4, 16, 0x18),
                ProductionSlotTypes = new TableLayout(0x4BF76, 10, 2),
                StartingTreasury = new TableLayout(0x49CE0, 8, 0x14),
                HeroNames = new StringListLayout(0x4A300, 63),
                ArmyNames = new StringListLayout(0x4C04C, 16),
                ClanNames = new StringListLayout(0x4F99F, 8)
            }
        };

        public static WarlordsBuildIdentification Identify(string sourceFolder, IEnumerable<WarlordsBuild> builds = null)
        {
            var result = new WarlordsBuildIdentification { SourceFolder = sourceFolder };
            if (string.IsNullOrWhiteSpace(sourceFolder) || !Directory.Exists(sourceFolder))
            {
                result.Errors.Add("Warlords folder was not found: " + sourceFolder);
                return result;
            }

            foreach (var build in builds ?? Known)
            {
                var exe = FindFile(sourceFolder, build.ExecutableFile);
                if (exe == null)
                {
                    result.Errors.Add($"{build.ExecutableFile} was not found in {sourceFolder}.");
                    continue;
                }

                var exeHash = Sha256(exe);
                if (!string.Equals(exeHash, build.ExecutableSha256, StringComparison.OrdinalIgnoreCase))
                {
                    result.Errors.Add($"{Path.GetFileName(exe)} has SHA-256 {exeHash}, which is not a supported Warlords build.");
                    continue;
                }

                var map = FindFile(sourceFolder, build.MapFile);
                if (map == null)
                {
                    result.Errors.Add($"{build.MapFile} was not found in {sourceFolder}.");
                    continue;
                }

                var mapHash = Sha256(map);
                if (!string.Equals(mapHash, build.MapSha256, StringComparison.OrdinalIgnoreCase))
                {
                    result.Errors.Add($"{Path.GetFileName(map)} has SHA-256 {mapHash}, which does not match supported build {build.Id}.");
                    continue;
                }

                result.Errors.Clear();
                result.Build = build;
                result.ExecutablePath = exe;
                result.MapPath = map;
                return result;
            }

            return result;
        }

        public static string Sha256(string path)
        {
            using (var stream = File.OpenRead(path))
            {
                return Sha256(stream);
            }
        }

        public static string Sha256(byte[] data)
        {
            using (var stream = new MemoryStream(data))
            {
                return Sha256(stream);
            }
        }

        private static string Sha256(Stream stream)
        {
            using (var sha = SHA256.Create())
            {
                return string.Concat(sha.ComputeHash(stream).Select(b => b.ToString("x2")));
            }
        }

        /// <summary>DOS file names are case-insensitive; match them that way on every host OS.</summary>
        public static string FindFile(string folder, string fileName)
        {
            return Directory.EnumerateFiles(folder)
                .FirstOrDefault(path => string.Equals(Path.GetFileName(path), fileName, StringComparison.OrdinalIgnoreCase));
        }
    }

    public sealed class WarlordsBuildIdentification
    {
        public string SourceFolder { get; set; }
        public WarlordsBuild Build { get; set; }
        public string ExecutablePath { get; set; }
        public string MapPath { get; set; }
        public List<string> Errors { get; } = new List<string>();
        public bool IsSupported => this.Build != null;
    }
}
