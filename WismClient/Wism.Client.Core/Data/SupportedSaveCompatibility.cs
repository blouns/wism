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
        public const string TombArtIlluriaFingerprint = "b4f5ee3b87981333a21ea6ef6777634c3ec0d937aaea351ed973d861d5e75613";
        public const string IlluriaOnlyFingerprint = "33e568ccb5d74c7414d6360b48717fe7532c73a276fdb7bf7af187105717d1d0";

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

        // Fixed reviewed pre-art layout in serialized game coordinates; never inferred from installed content.
        private static readonly Dictionary<string, Site> CorrectedSites = new Dictionary<string, Site>(StringComparer.Ordinal)
        {
            { "TempleofIris", new Site(22, 89, "Temple") },
            { "SeeroftheRiver", new Site(45, 125, "Temple") },
            { "TempleofEmrik", new Site(72, 98, "Temple") },
            { "GoldenLibrary", new Site(102, 154, "Temple") },
            { "GreatLibrary", new Site(11, 38, "Temple") },
            { "TempleofMiridine", new Site(38, 62, "Temple") },
            { "TempleofLurinth", new Site(74, 8, "Temple") },
            { "GrandOracle", new Site(105, 22, "Temple") },
            { "GreyportRuins", new Site(21, 131, "Ruins") },
            { "EmperorsCrypt", new Site(7, 121, "Ruins") },
            { "HarvestStone", new Site(18, 102, "Ruins") },
            { "OldWoodsTower", new Site(12, 101, "Ruins") },
            { "DruidsTemple", new Site(29, 131, "Ruins") },
            { "RuinsofKabor", new Site(49, 144, "Ruins") },
            { "NirnsCrypt", new Site(44, 98, "Ruins") },
            { "NirnsDeep", new Site(45, 84, "Ruins") },
            { "MirksDecay", new Site(55, 119, "Ruins") },
            { "WizardsHearth", new Site(69, 137, "Ruins") },
            { "DragonHalls", new Site(68, 89, "Ruins") },
            { "Bridgetower", new Site(76, 114, "Ruins") },
            { "CryptofMolok", new Site(92, 149, "Ruins") },
            { "HallsofChaos", new Site(100, 93, "Ruins") },
            { "DragontowerRuins", new Site(86, 105, "Ruins") },
            { "NevDolar", new Site(93, 87, "Ruins") },
            { "TheOldInn", new Site(16, 56, "Ruins") },
            { "ThroneofHoran", new Site(24, 33, "Ruins") },
            { "ThroneofBalnor", new Site(18, 22, "Ruins") },
            { "GiantsTomb", new Site(24, 29, "Ruins") },
            { "TowerofDeath", new Site(33, 74, "Ruins") },
            { "RuinsofHaviel", new Site(42, 37, "Ruins") },
            { "DuskStone", new Site(34, 10, "Ruins") },
            { "DawnStone", new Site(37, 10, "Ruins") },
            { "Gemhold", new Site(69, 23, "Ruins") },
            { "DarkBarrows", new Site(66, 53, "Ruins") },
            { "DwarfHalls", new Site(57, 74, "Ruins") },
            { "Guardian", new Site(77, 34, "Ruins") },
            { "TowerofNight", new Site(100, 46, "Ruins") },
            { "CryptofBaal", new Site(87, 30, "Ruins") },
            { "TombofNaar", new Site(82, 38, "Ruins") },
            { "Monolyth", new Site(94, 33, "Ruins") },
        };

        public static bool CanLoadKnownIlluriaRevision(
            ModKitCompatibilityReport installed, ModKitSelectionEntity saved, WorldEntity world)
        {
            if (installed == null || installed.Status != ModKitCompatibilityStatus.FingerprintMismatch ||
                installed.Issues.Count(issue => issue.Severity == ModKitValidationSeverity.Error) != 1 ||
                !installed.Issues.Any(issue => issue.Severity == ModKitValidationSeverity.Error &&
                    issue.Code == "save-mod-fingerprint-mismatch") ||
                world == null || world.Name != "Illuria" || world.MapXUpperBound != 109 ||
                world.MapYUpperBound != 156 || world.Locations == null)
                return false;

            var original = IsBundledIlluria(saved, OriginalIlluriaFingerprint);
            var restricted = IsBundledIlluria(installed.Selection, IlluriaOnlyFingerprint);
            var correctedToArt = IsBundledIlluria(saved, CorrectedIlluriaFingerprint) &&
                (IsBundledIlluria(installed.Selection, TombArtIlluriaFingerprint) || restricted);
            var tombToRestricted = IsBundledIlluria(saved, TombArtIlluriaFingerprint) && restricted;
            if (!(original && (IsBundledIlluria(installed.Selection, CorrectedIlluriaFingerprint) ||
                               IsBundledIlluria(installed.Selection, TombArtIlluriaFingerprint) || restricted)) &&
                !correctedToArt && !tombToRestricted)
                return false;

            try { ValidateSiteLinks(world); }
            catch (InvalidDataException) { return false; }

            // A resaved historical campaign retains its 39 sites even under the corrected selection.
            return MatchesSites(world, OriginalSites) ||
                ((correctedToArt || tombToRestricted) && MatchesSites(world, CorrectedSites));
        }

        private static bool MatchesSites(WorldEntity world, Dictionary<string, Site> sites)
        {
            if (world.Locations.Length != sites.Count) return false;
            foreach (var location in world.Locations)
            {
                if (!sites.TryGetValue(location.LocationShortName, out var site) ||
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
                selection.World == "Illuria" && string.IsNullOrWhiteSpace(selection.ModRootId) &&
                (selection.PackIds?.Length ?? 0) == 0 &&
                (selection.PackVersions?.Length ?? 0) == 0 &&
                string.Equals(selection.ContentFingerprint, fingerprint, StringComparison.OrdinalIgnoreCase);
        }

        public static bool SelectionsAgree(ModKitSelectionEntity first, ModKitSelectionEntity second)
        {
            if (first == null || second == null) return true;
            return first.SchemaVersion == second.SchemaVersion && first.ProfileId == second.ProfileId &&
                first.ProfileVersion == second.ProfileVersion && first.World == second.World &&
                string.Equals(first.ModRootId ?? string.Empty, second.ModRootId ?? string.Empty, StringComparison.OrdinalIgnoreCase) &&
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
