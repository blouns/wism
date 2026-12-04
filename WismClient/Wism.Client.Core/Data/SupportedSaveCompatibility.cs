using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Wism.Client.Data.Entities;
using Wism.Client.Modules.Profiles;

namespace Wism.Client.Data
{
    /// <summary>Read-only checks on serialized sites; does not reconstruct a Game or World.</summary>
    public static class SupportedSaveCompatibility
    {
        public const string OriginalIlluriaFingerprint = "4637685eeeef639796d5089d7dc1eb151125f61ba2fef0a1f668897473c97eb4";
        public const string CorrectedIlluriaFingerprint = "6f0f8e55063948014dab9a93dcd496393523269a2cdbe57d5f4b7c9620b543c8";

        private sealed class Site
        {
            internal Site(int x, int y, string terrain) { X = x; Y = y; Terrain = terrain; }
            internal readonly int X;
            internal readonly int Y;
            internal readonly string Terrain;
        }

        // Serialized game coordinates, not file/editor coordinates. Only this exact historical layout
        // can use the exception below. A future content revision needs a separately reviewed transition.
        private static readonly Dictionary<string, Site> OriginalSites = new Dictionary<string, Site>(StringComparer.Ordinal)
        {
            { "TempleofIris", new Site(22, 89, "Temple") },
            { "SeeroftheRiver", new Site(72, 98, "Temple") },
            { "TempleofEmrik", new Site(102, 154, "Temple") },
            { "GoldenLibrary", new Site(11, 38, "Temple") },
            { "GreatLibrary", new Site(38, 62, "Temple") },
            { "TempleofMiridine", new Site(74, 8, "Temple") },
            { "TempleofLurinth", new Site(105, 22, "Temple") },
            { "GrandOracle", new Site(21, 131, "Temple") },
            { "GreyportRuins", new Site(7, 121, "Ruins") },
            { "EmperorsCrypt", new Site(18, 102, "Ruins") },
            { "HarvestStone", new Site(12, 101, "Ruins") },
            { "OldWoodsTower", new Site(29, 131, "Tower") },
            { "DruidsTemple", new Site(49, 144, "Ruins") },
            { "RuinsofKabor", new Site(44, 98, "Ruins") },
            { "NirnsCrypt", new Site(45, 84, "Ruins") },
            { "NirnsDeep", new Site(55, 119, "Ruins") },
            { "MirksDecay", new Site(69, 137, "Ruins") },
            { "WizardsHearth", new Site(68, 89, "Ruins") },
            { "DragonHalls", new Site(76, 114, "Ruins") },
            { "Bridgetower", new Site(92, 149, "Tower") },
            { "CryptofMolok", new Site(100, 93, "Ruins") },
            { "HallsofChaos", new Site(86, 105, "Ruins") },
            { "DragontowerRuins", new Site(93, 87, "Tower") },
            { "NevDolar", new Site(16, 56, "Ruins") },
            { "TheOldInn", new Site(24, 33, "Ruins") },
            { "ThroneofHoran", new Site(18, 22, "Ruins") },
            { "ThroneofBalnor", new Site(24, 29, "Ruins") },
            { "GiantsTomb", new Site(33, 74, "Ruins") },
            { "TowerofDeath", new Site(42, 37, "Tower") },
            { "RuinsofHaviel", new Site(34, 10, "Ruins") },
            { "DuskStone", new Site(37, 10, "Ruins") },
            { "DawnStone", new Site(69, 23, "Ruins") },
            { "Gemhold", new Site(66, 53, "Ruins") },
            { "DarkBarrows", new Site(57, 74, "Ruins") },
            { "DwarfHalls", new Site(77, 34, "Ruins") },
            { "Guardian", new Site(100, 46, "Ruins") },
            { "TowerofNight", new Site(87, 30, "Tower") },
            { "CryptofBaal", new Site(82, 38, "Ruins") },
            { "TombofNaar", new Site(94, 33, "Ruins") }
        };

        public static bool CanLoadKnownIlluriaRevision(
            ModKitCompatibilityReport installed, ModKitSelectionEntity saved, WorldEntity world)
        {
            if (installed == null || installed.Status != ModKitCompatibilityStatus.FingerprintMismatch ||
                !IsBundledIlluria(saved, OriginalIlluriaFingerprint) ||
                !IsBundledIlluria(installed.Selection, CorrectedIlluriaFingerprint) ||
                installed.Issues.Count(issue => issue.Severity == ModKitValidationSeverity.Error) != 1 ||
                !installed.Issues.Any(issue => issue.Severity == ModKitValidationSeverity.Error &&
                    issue.Code == "save-mod-fingerprint-mismatch") ||
                world == null || world.Name != "Illuria" || world.MapXUpperBound != 109 ||
                world.MapYUpperBound != 156 || world.Locations == null ||
                world.Locations.Length != OriginalSites.Count)
                return false;

            try { ValidateSiteLinks(world); }
            catch (InvalidDataException) { return false; }

            foreach (var location in world.Locations)
            {
                if (!OriginalSites.TryGetValue(location.LocationShortName, out var site) ||
                    location.X != site.X || location.Y != site.Y ||
                    world.Tiles[location.X + location.Y * 109].TerrainShortName != site.Terrain)
                    return false;
            }
            return true;
        }

        private static bool IsBundledIlluria(ModKitSelectionEntity selection, string fingerprint)
        {
            return selection != null && selection.SchemaVersion == 1 &&
                selection.ProfileId == "classic-warlords" && selection.ProfileVersion == "1.0.0" &&
                selection.World == "Illuria" && (selection.PackIds?.Length ?? 0) == 0 &&
                (selection.PackVersions?.Length ?? 0) == 0 &&
                string.Equals(selection.ContentFingerprint, fingerprint, StringComparison.OrdinalIgnoreCase);
        }

        public static bool SelectionsAgree(ModKitSelectionEntity first, ModKitSelectionEntity second)
        {
            if (first == null || second == null) return true;
            return first.SchemaVersion == second.SchemaVersion && first.ProfileId == second.ProfileId &&
                first.ProfileVersion == second.ProfileVersion && first.World == second.World &&
                string.Equals(first.ContentFingerprint, second.ContentFingerprint, StringComparison.OrdinalIgnoreCase) &&
                (first.PackIds ?? Array.Empty<string>()).SequenceEqual(second.PackIds ?? Array.Empty<string>()) &&
                (first.PackVersions ?? Array.Empty<string>()).SequenceEqual(second.PackVersions ?? Array.Empty<string>());
        }

        public static void ValidateSiteLinks(WorldEntity world)
        {
            if (world == null || world.MapXUpperBound <= 0 || world.MapYUpperBound <= 0 ||
                world.Tiles == null || (long)world.MapXUpperBound * world.MapYUpperBound != world.Tiles.Length)
                throw new InvalidDataException("The saved world's tile dimensions are invalid.");

            var sites = new Dictionary<string, LocationEntity>(StringComparer.OrdinalIgnoreCase);
            var cells = new HashSet<int>();
            foreach (var site in world.Locations ?? Array.Empty<LocationEntity>())
            {
                if (site == null || string.IsNullOrWhiteSpace(site.LocationShortName) ||
                    sites.ContainsKey(site.LocationShortName) ||
                    site.X < 0 || site.Y < 0 || site.X >= world.MapXUpperBound || site.Y >= world.MapYUpperBound ||
                    !cells.Add(site.X + site.Y * world.MapXUpperBound))
                    throw new InvalidDataException("The saved world has invalid or duplicate sites.");
                sites.Add(site.LocationShortName, site);
                foreach (var city in world.Cities ?? Array.Empty<CityEntity>())
                {
                    if (city != null && site.X >= city.X && (long)site.X < (long)city.X + 2 &&
                        site.Y >= city.Y && (long)site.Y < (long)city.Y + 2)
                        throw new InvalidDataException("A saved site overlaps a city.");
                }
            }

            var linked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < world.Tiles.Length; i++)
            {
                var tile = world.Tiles[i];
                if (tile == null || tile.X != i % world.MapXUpperBound || tile.Y != i / world.MapXUpperBound)
                    throw new InvalidDataException("The saved world's flattened tile coordinates are invalid.");
                if (string.IsNullOrEmpty(tile.LocationShortName)) continue;
                if (!sites.TryGetValue(tile.LocationShortName, out var site) ||
                    tile.LocationShortName != site.LocationShortName || site.X != tile.X || site.Y != tile.Y ||
                    !linked.Add(tile.LocationShortName) || !string.IsNullOrEmpty(tile.CityShortName))
                    throw new InvalidDataException("The saved world has inconsistent site tile links.");
            }
            if (linked.Count != sites.Count)
                throw new InvalidDataException("A saved site is missing its tile link.");
        }
    }
}
