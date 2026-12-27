using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Wism.ModKit.Warlords
{
    public sealed class WarlordsImportOptions
    {
        public string SourceFolder { get; set; }
        public string OutputFolder { get; set; }
        public string ModId { get; set; } = "warlords-classic";
        public string ImporterVersion { get; set; } = "0.1.0";
        public bool Overwrite { get; set; }
        public IEnumerable<WarlordsBuild> Builds { get; set; }
        public WarlordsClassicAdapter Adapter { get; set; }
    }

    public sealed class WarlordsImportResult
    {
        public bool Succeeded { get; set; }
        public string BuildId { get; set; }
        public string OutputFolder { get; set; }
        public string ProfileId { get; set; }
        public string WorldId { get; set; }
        public int ClanCount { get; set; }
        public int CityCount { get; set; }
        public int LocationCount { get; set; }
        public List<string> Errors { get; } = new List<string>();
        public List<string> Warnings { get; } = new List<string>();
        public List<string> FilesWritten { get; } = new List<string>();
    }

    /// <summary>
    ///     Reads a supported Warlords install and writes a complete local WISM mod root.
    ///     Output is deterministic: no timestamps or absolute paths are written.
    /// </summary>
    public static class WarlordsModImporter
    {
        public const string Manual = "derived-from-manual";
        public const string Install = "read-from-install";
        public const string Policy = "adapter-policy";

        public static WarlordsImportResult Import(WarlordsImportOptions options)
        {
            var result = new WarlordsImportResult { OutputFolder = options.OutputFolder };
            var identification = WarlordsBuildCatalog.Identify(options.SourceFolder, options.Builds);
            if (!identification.IsSupported)
            {
                result.Errors.AddRange(identification.Errors);
                return result;
            }

            if (string.IsNullOrWhiteSpace(options.OutputFolder))
            {
                result.Errors.Add("An output folder is required.");
                return result;
            }

            if (Directory.Exists(options.OutputFolder) && Directory.EnumerateFileSystemEntries(options.OutputFolder).Any() && !options.Overwrite)
            {
                result.Errors.Add("Output folder is not empty: " + options.OutputFolder + ". Pass overwrite=true to replace it.");
                return result;
            }

            if (!IsValidModId(options.ModId))
            {
                result.Errors.Add("Mod id '" + options.ModId + "' is invalid. Use 1-64 ASCII letters, digits, '-', '_' or '.'.");
                return result;
            }

            WarlordsSource source;
            try
            {
                source = WarlordsSource.Load(identification);
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is IOException)
            {
                result.Errors.Add(ex.Message);
                return result;
            }

            var files = Build(source, options.Adapter ?? WarlordsClassicAdapter.LoadDefault(), options, identification, result);
            if (result.Errors.Count > 0)
            {
                return result;
            }

            var sheets = new Dictionary<string, byte[]>();
            if (identification.Build.Id == "warlords-dos-131083")
            {
                try
                {
                    foreach (var name in new[] { IndexedSheet.Armies, IndexedSheet.Scenery })
                        sheets.Add(IndexedSheet.RelativePath(name), IndexedSheet.ReadSource(options.SourceFolder, name));
                }
                catch (InvalidDataException error)
                {
                    result.Errors.Add(error.Message);
                    return result;
                }
            }

            // Write into a staging folder first so a failure never leaves a half-written mod behind.
            var target = Path.GetFullPath(options.OutputFolder).TrimEnd('/', '\\');
            var input = Path.GetFullPath(options.SourceFolder).TrimEnd('/', '\\');
            var separator = Path.DirectorySeparatorChar;
            if ((input + separator).StartsWith(target + separator, StringComparison.OrdinalIgnoreCase) ||
                (target + separator).StartsWith(input + separator, StringComparison.OrdinalIgnoreCase))
            {
                result.Errors.Add("Choose an output folder separate from the source installation.");
                return result;
            }

            var staging = target + ".importing-" + Guid.NewGuid().ToString("N");
            var backup = target + ".previous-" + Guid.NewGuid().ToString("N");
            try
            {
                foreach (var file in files.OrderBy(f => f.Key, StringComparer.Ordinal))
                {
                    var path = Path.GetFullPath(Path.Combine(staging, file.Key.Replace('/', separator)));
                    if (!path.StartsWith(staging + separator, StringComparison.Ordinal))
                        throw new InvalidDataException("Invalid pack path.");
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllText(path, file.Value, new UTF8Encoding(false));
                    result.FilesWritten.Add(file.Key);
                }

                foreach (var sheet in sheets)
                {
                    var path = Path.Combine(staging, sheet.Key);
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllBytes(path, sheet.Value);
                    result.FilesWritten.Add(sheet.Key);
                }

                if (Directory.Exists(target))
                {
                    if (!Directory.EnumerateFileSystemEntries(target).Any())
                        Directory.Delete(target, false);
                    else
                    {
                        var manifest = Path.Combine(target, "modroot.json");
                        if (!options.Overwrite || !File.Exists(manifest) ||
                            (string)JObject.Parse(File.ReadAllText(manifest))["id"] != options.ModId)
                        {
                            result.Errors.Add("Output is not the same pack. Choose an empty folder.");
                            return result;
                        }
                        Directory.Move(target, backup);
                    }
                }
                try { Directory.Move(staging, target); }
                catch
                {
                    if (Directory.Exists(backup) && !Directory.Exists(target)) Directory.Move(backup, target);
                    throw;
                }
            }
            finally
            {
                if (Directory.Exists(staging)) Directory.Delete(staging, true);
            }
            result.Succeeded = true;
            return result;
        }

        /// <summary>Builds every output file in memory, keyed by mod-root-relative path with forward slashes.</summary>
        public static IDictionary<string, string> Build(
            WarlordsSource source,
            WarlordsClassicAdapter adapter,
            WarlordsImportOptions options,
            WarlordsBuildIdentification identification,
            WarlordsImportResult result)
        {
            var build = source.Build;
            var world = build.WorldId;
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            var provenance = new JObject();

            var cities = source.ReadCities();
            var sites = source.ReadSites();
            var armyNames = source.ReadStrings(build.ArmyNames);
            var clanNames = source.ReadStrings(build.ClanNames);
            var heroNames = source.ReadStrings(build.HeroNames);
            var items = source.ReadItems();
            var slotTypes = source.ReadProductionSlotTypes();

            // Clans: one per owner slot that holds a starting city. The count comes from the data.
            var clanSlots = cities.Where(c => c.OwnerSlot != build.NeutralOwnerSlot)
                .Select(c => c.OwnerSlot).Distinct().OrderBy(s => s).ToList();
            var clanIdBySlot = new Dictionary<int, string>();
            foreach (var slot in clanSlots)
            {
                if (!adapter.ClanIds.TryGetValue(slot, out var id))
                {
                    result.Errors.Add($"Owner slot {slot} has no clan id in the adapter.");
                    continue;
                }

                if (slot >= clanNames.Count)
                {
                    result.Errors.Add($"Owner slot {slot} has no clan name in the executable.");
                    continue;
                }

                clanIdBySlot[slot] = id;
            }

            string ClanFor(int slot) => slot == build.NeutralOwnerSlot ? adapter.NeutralClanId : clanIdBySlot[slot];

            var usedCityIds = new HashSet<string>(StringComparer.Ordinal);
            var cityRows = new JArray();
            var capitals = new Dictionary<int, string>();
            foreach (var city in cities)
            {
                if (city.OwnerSlot != build.NeutralOwnerSlot && !clanIdBySlot.ContainsKey(city.OwnerSlot))
                {
                    continue;
                }

                var id = UniqueId(ShortId(city.Name), usedCityIds);
                if (city.OwnerSlot != build.NeutralOwnerSlot)
                {
                    if (capitals.ContainsKey(city.OwnerSlot))
                    {
                        result.Errors.Add($"Owner slot {city.OwnerSlot} starts with more than one city ({capitals[city.OwnerSlot]}, {id}).");
                    }

                    capitals[city.OwnerSlot] = id;
                }

                var production = new JArray();
                for (var slot = 0; slot < WarlordsSource.ProductionSlotCount; slot++)
                {
                    if (!city.SlotEnabled[slot])
                    {
                        continue;
                    }

                    var armyType = adapter.ProductionSlotArmyTypes[slot];
                    production.Add(new JObject
                    {
                        ["ArmyInfoName"] = adapter.ArmyIds[armyType],
                        ["Moves"] = city.SlotMoves[slot],
                        ["Strength"] = city.SlotStrength[slot],
                        ["TurnsToProduce"] = city.SlotTurns[slot],
                        ["Upkeep"] = city.SlotCost[slot]
                    });
                }

                if (!InBounds(source, city.X, city.Y) || !InBounds(source, city.X + 1, city.Y + 1))
                {
                    result.Errors.Add($"City {city.Name} at ({city.X},{city.Y}) is outside the map.");
                }

                cityRows.Add(new JObject
                {
                    ["ClanName"] = ClanFor(city.OwnerSlot),
                    ["Defense"] = city.Tier,
                    ["DisplayName"] = city.Name,
                    ["Income"] = city.Income,
                    ["ProductionInfos"] = production,
                    ["ShortName"] = id,
                    ["X"] = city.X,
                    ["Y"] = source.MapHeight - 1 - city.Y,
                    ["SourceY"] = city.Y,
                    ["SourceRecordIndex"] = city.Index,
                    ["SourceFileOffset"] = city.FileOffset,
                    ["SourceSpecialSpawnDirection"] = city.SpecialSpawnDirection
                });
            }

            provenance["City.json"] = Fields(
                ("ShortName", Policy), ("DisplayName", Install), ("X", Install), ("Y", Policy + " (height - 1 - SourceY)"), ("SourceY", Install), ("Defense", Install),
                ("ClanName", Install), ("Income", Install), ("ProductionInfos.ArmyInfoName", Policy),
                ("ProductionInfos.TurnsToProduce", Install), ("ProductionInfos.Strength", Install),
                ("ProductionInfos.Moves", Install), ("ProductionInfos.Upkeep", Install + " (gold cost array; WISM treats it as Upkeep)"),
                ("SourceSpecialSpawnDirection", Install + " (+0x4F direction index for slot-5 naval deployment; not used by WISM yet)"));

            // Clans. The treasury words are the balance before the first income credit; WISM credits
            // city income at the start of every turn, including the first, so they map to StartingGold.
            var treasury = source.ReadStartingTreasury();
            var clanRows = new JArray();
            foreach (var slot in clanSlots.Where(clanIdBySlot.ContainsKey))
            {
                var row = new JObject
                {
                    ["ShortName"] = clanIdBySlot[slot],
                    ["DisplayName"] = clanNames[slot],
                    ["Capitol"] = capitals.TryGetValue(slot, out var capital) ? capital : "None"
                };
                Merge(row, adapter.ClanManual.TryGetValue(slot, out var manual) ? manual : null);
                if (treasury != null && slot >= 0 && slot < treasury.Length)
                {
                    row["StartingGold"] = treasury[slot];
                }

                clanRows.Add(row);
            }

            var neutral = new JObject
            {
                ["ShortName"] = adapter.NeutralClanId,
                ["DisplayName"] = adapter.NeutralClanId,
                ["Capitol"] = "None"
            };
            Merge(neutral, adapter.NeutralClanManual);
            clanRows.Add(neutral);
            provenance["Clan.json"] = Fields(("ShortName", Policy), ("DisplayName", Install), ("Capitol", Install),
                ("PrimaryColor", Manual), ("SecondaryColor", Manual),
                ("StartingGold", treasury != null ? Install + " (treasury before the first income credit)" : Manual));

            // Armies.
            var armyRows = new JArray();
            for (var type = 0; type < armyNames.Count; type++)
            {
                if (!adapter.ArmyIds.TryGetValue(type, out var id))
                {
                    result.Errors.Add($"Army type {type} ({armyNames[type]}) has no army id in the adapter.");
                    continue;
                }

                var row = new JObject { ["DisplayName"] = armyNames[type], ["ShortName"] = id };
                Merge(row, adapter.ArmyManual.TryGetValue(type, out var manual) ? manual : null);
                armyRows.Add(row);
            }

            provenance["Army.json"] = Fields(("ShortName", Policy), ("DisplayName", Install), ("Strength", Manual), ("Moves", Manual),
                ("TerrainMovementCosts", Manual), ("TerrainCombatModifiers", Manual), ("CanWalk", Manual), ("CanFloat", Manual),
                ("CanFly", Manual), ("IsSpecial", Manual));

            // Artifacts.
            var usedItemIds = new HashSet<string>(StringComparer.Ordinal);
            var artifactRows = new JArray();
            foreach (var item in items)
            {
                if (!adapter.ItemBonusTypes.TryGetValue(item.BonusType, out var bonusField))
                {
                    result.Errors.Add($"Item {item.Name} has unknown bonus type {item.BonusType}.");
                    continue;
                }

                artifactRows.Add(new JObject
                {
                    ["ShortName"] = UniqueId(TitleCaseId(item.Name), usedItemIds),
                    ["DisplayName"] = item.Name,
                    ["CommandBonus"] = bonusField == "CommandBonus" ? item.BonusAmount : 0,
                    ["CombatBonus"] = bonusField == "CombatBonus" ? item.BonusAmount : 0
                });
            }

            provenance["Artifact.json"] = Fields(("ShortName", Policy), ("DisplayName", Install), ("CommandBonus", Install), ("CombatBonus", Install));

            // Locations: the decoded site table.
            var usedSiteIds = new HashSet<string>(StringComparer.Ordinal);
            var locationRows = new JArray();
            foreach (var site in sites)
            {
                if (!adapter.LocationKinds.TryGetValue(site.KindCode, out var kind))
                {
                    result.Errors.Add($"Site {site.Name} has unknown kind code {site.KindCode}.");
                    continue;
                }

                if (!InBounds(source, site.X, site.Y))
                {
                    result.Errors.Add($"Site {site.Name} at ({site.X},{site.Y}) is outside the map.");
                    continue;
                }

                locationRows.Add(new JObject
                {
                    ["ShortName"] = UniqueId(ShortId(site.Name), usedSiteIds),
                    ["DisplayName"] = site.Name,
                    ["Kind"] = kind.Kind,
                    ["Terrain"] = kind.Terrain,
                    ["X"] = site.X,
                    ["Y"] = source.MapHeight - 1 - site.Y,
                    ["SourceY"] = site.Y,
                    ["SourceKindCode"] = site.KindCode,
                    ["SourceRecordIndex"] = site.Index,
                    ["SourceFileOffset"] = site.FileOffset
                });
            }

            provenance["Location.json"] = Fields(("ShortName", Policy), ("DisplayName", Install), ("Kind", Policy), ("Terrain", Policy), ("X", Install), ("Y", Policy + " (height - 1 - SourceY)"), ("SourceY", Install));

            // Map.
            var width = build.MapWidth;
            var height = source.MapHeight;
            var terrain = new string[width, height];
            var anchors = new List<(int X, int Y)>();
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var word = source.MapWord(x, y);
                    if (word == adapter.SiteAnchorWord)
                    {
                        anchors.Add((x, y));
                    }
                    else if (adapter.TerrainByMapWord.TryGetValue(word, out var name))
                    {
                        terrain[x, y] = name;
                    }
                    else
                    {
                        result.Errors.Add($"Map word 0x{word:X4} at ({x},{y}) has no terrain in the adapter.");
                    }
                }
            }

            // Only legacy adapters without an explicit mapping infer ground from nearby tiles.
            var mappedAnchor = adapter.TerrainByMapWord.TryGetValue(adapter.SiteAnchorWord, out var anchorTerrain);
            foreach (var anchor in anchors)
            {
                if (mappedAnchor)
                {
                    terrain[anchor.X, anchor.Y] = anchorTerrain;
                    continue;
                }
                terrain[anchor.X, anchor.Y] = adapter.SiteAnchorTerrainOverrides.TryGetValue($"{anchor.X},{anchor.Y}", out var reviewed)
                    ? reviewed
                    : NeighbourMajority(terrain, anchor.X, anchor.Y, width, height);
            }

            var tiles = new JArray();
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    // The installation stores north first. WISM's origin is the southwest cell.
                    var sourceY = height - 1 - y;
                    var word = source.MapWord(x, sourceY);
                    tiles.Add(new JObject
                    {
                        ["X"] = x,
                        ["Y"] = y,
                        ["TerrainShortName"] = terrain[x, sourceY],
                        ["SourceRawWord"] = "0x" + word.ToString("X4")
                    });
                }
            }

            var map = new JObject
            {
                ["Name"] = world,
                ["MapXUpperBound"] = width,
                ["MapYUpperBound"] = height,
                ["SourceMapLayout"] = $"{build.MapFile} {width}x{height} one little-endian word per cell",
                ["Tiles"] = tiles
            };
            provenance["Map.json"] = Fields(("MapXUpperBound", Install), ("MapYUpperBound", Install), ("SourceRawWord", Install),
                ("TerrainShortName", Policy + (mappedAnchor ? " (terrain by map word)" :
                    " (terrain by map word; site anchors take the neighbour majority)")));

            var anchorRows = new JArray();
            var anchorIndex = 0;
            foreach (var anchor in anchors.OrderBy(a => a.Y).ThenBy(a => a.X))
            {
                anchorIndex++;
                anchorRows.Add(new JObject
                {
                    ["ShortName"] = $"S17W{anchorIndex:00}",
                    ["AnchorId"] = $"S17W-{anchorIndex:00}",
                    ["DisplayName"] = mappedAnchor ? $"{anchorTerrain} S17W-{anchorIndex:00}" : $"Structural Anchor S17W-{anchorIndex:00}",
                    ["X"] = anchor.X,
                    ["Y"] = source.MapHeight - 1 - anchor.Y,
                    ["SourceY"] = anchor.Y,
                    ["MapByteOffset"] = (anchor.Y * width + anchor.X) * 2,
                    ["Terrain"] = mappedAnchor ? anchorTerrain : "Ruins",
                    ["SourceRawWord"] = "0x" + adapter.SiteAnchorWord.ToString("X4")
                });
            }

            // Heroes.
            var hero = new JObject
            {
                ["RecruitingStrategy"] = adapter.HeroRecruitingStrategy.DeepClone(),
                ["HeroNames"] = new JArray(heroNames)
            };
            provenance["Hero.json"] = Fields(("HeroNames", Install), ("RecruitingStrategy", Policy));

            // Manual-derived files.
            var clanIds = new HashSet<string>(clanRows.Select(c => (string)c["ShortName"]), StringComparer.Ordinal);
            var clanTerrain = new JArray(adapter.ManualClanTerrainModifiers.Where(m => clanIds.Contains((string)m["ClanName"])));
            provenance["Terrain.json"] = Fields(("*", Manual));
            provenance["ClanTerrainModifier.json"] = Fields(("*", Manual));

            var profileId = options.ModId;
            var profile = new JObject
            {
                ["schemaVersion"] = 1,
                ["id"] = profileId,
                ["version"] = options.ImporterVersion,
                ["minWismVersion"] = "0.1.0",
                ["displayName"] = "Warlords (imported from your install)",
                ["baseWorld"] = world,
                ["modeId"] = "classic",
                ["enabledPacks"] = new JArray(),
                ["modRoot"] = "mod",
                ["unityScene"] = $"Assets/Scenes/{world}.unity",
                ["launch"] = new JObject
                {
                    ["world"] = world,
                    ["seed"] = 1990,
                    ["clans"] = clanRows.Count - 1,
                    ["maxTurns"] = 0,
                    ["scenario"] = "standard"
                }
            };

            var sourceFiles = new JObject
            {
                [Path.GetFileName(identification.ExecutablePath)] = WarlordsBuildCatalog.Sha256(identification.ExecutablePath),
                [Path.GetFileName(identification.MapPath)] = WarlordsBuildCatalog.Sha256(identification.MapPath)
            };

            var provenanceFile = new JObject
            {
                ["schemaVersion"] = 1,
                ["importer"] = "Wism.ModKit.Warlords",
                ["importerVersion"] = options.ImporterVersion,
                ["buildId"] = build.Id,
                ["sourceFiles"] = sourceFiles,
                ["redistribution"] = "Generated locally from the player's own Warlords files. Do not redistribute.",
                ["files"] = provenance,
                ["sourceMovementProfiles"] = new JArray(source.ReadMovementProfiles().Select(m => new JObject
                {
                    ["armyType"] = m.ArmyType,
                    ["classCosts"] = new JArray(m.ClassCosts)
                }))
            };

            var modRoot = new JObject
            {
                ["schemaVersion"] = 1,
                ["id"] = options.ModId,
                ["version"] = options.ImporterVersion,
                ["displayName"] = "Warlords (imported from your install)",
                ["source"] = $"Wism.ModKit.Warlords {options.ImporterVersion}, build {build.Id}"
            };

            files["Army.json"] = Json(armyRows);
            files["Artifact.json"] = Json(artifactRows);
            files["Clan.json"] = Json(clanRows);
            files["ClanTerrainModifier.json"] = Json(clanTerrain);
            files["Hero.json"] = Json(hero);
            files["Terrain.json"] = Json(adapter.ManualTerrain);
            files[$"Worlds/{world}/City.json"] = Json(cityRows);
            files[$"Worlds/{world}/Location.json"] = Json(locationRows);
            files[$"Worlds/{world}/Map.json"] = Json(map);
            files[$"Worlds/{world}/SiteAnchor.json"] = Json(anchorRows);
            files[$"Profiles/{profileId}/profile.json"] = Json(profile);
            files["provenance.json"] = Json(provenanceFile);
            files["modroot.json"] = Json(modRoot);

            result.BuildId = build.Id;
            result.ProfileId = profileId;
            result.WorldId = world;
            result.ClanCount = clanRows.Count - 1;
            result.CityCount = cityRows.Count;
            result.LocationCount = locationRows.Count;
            return files;
        }

        public static string ShortId(string displayName)
        {
            return Regex.Replace(displayName ?? string.Empty, "[^A-Za-z0-9]", string.Empty);
        }

        /// <summary>Capitalises each word before stripping, so "Crown of Loriel" becomes "CrownOfLoriel".</summary>
        public static string TitleCaseId(string displayName)
        {
            var words = (displayName ?? string.Empty).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(w => char.ToUpperInvariant(w[0]) + w.Substring(1));
            return ShortId(string.Join(" ", words));
        }

        private static string UniqueId(string id, HashSet<string> used)
        {
            var candidate = string.IsNullOrEmpty(id) ? "Unnamed" : id;
            var n = 2;
            var unique = candidate;
            while (!used.Add(unique))
            {
                unique = candidate + n++;
            }

            return unique;
        }

        private static bool IsValidModId(string id)
        {
            if (string.IsNullOrWhiteSpace(id) || id.Length > 64 || id == "." || id == "..")
            {
                return false;
            }

            return id.All(c => (c < 128 && char.IsLetterOrDigit(c)) || c == '-' || c == '_' || c == '.');
        }

        private static bool InBounds(WarlordsSource source, int x, int y)
        {
            return x >= 0 && y >= 0 && x < source.Build.MapWidth && y < source.MapHeight;
        }

        /// <summary>Majority terrain of the eight neighbours; ties go to the earliest in reading order.</summary>
        private static string NeighbourMajority(string[,] terrain, int x, int y, int width, int height)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            var order = new List<string>();
            for (var dy = -1; dy <= 1; dy++)
            {
                for (var dx = -1; dx <= 1; dx++)
                {
                    var nx = x + dx;
                    var ny = y + dy;
                    if ((dx == 0 && dy == 0) || nx < 0 || ny < 0 || nx >= width || ny >= height || terrain[nx, ny] == null)
                    {
                        continue;
                    }

                    var name = terrain[nx, ny];
                    if (!counts.ContainsKey(name))
                    {
                        counts[name] = 0;
                        order.Add(name);
                    }

                    counts[name]++;
                }
            }

            return order.Count == 0 ? "Grass" : order.OrderByDescending(n => counts[n]).First();
        }

        private static void Merge(JObject target, JObject manual)
        {
            if (manual == null)
            {
                return;
            }

            foreach (var property in manual.Properties())
            {
                target[property.Name] = property.Value.DeepClone();
            }
        }

        private static JObject Fields(params (string Field, string Source)[] fields)
        {
            var obj = new JObject();
            foreach (var (field, source) in fields)
            {
                obj[field] = source;
            }

            return obj;
        }

        private static string Json(JToken token)
        {
            return token.ToString(Formatting.Indented).Replace("\r\n", "\n") + "\n";
        }
    }
}
