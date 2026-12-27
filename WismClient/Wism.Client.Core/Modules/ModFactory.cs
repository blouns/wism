using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Wism.Client.Common;
using Wism.Client.Core;
using Wism.Client.Core.Heros;
using Wism.Client.Factories;
using Wism.Client.MapObjects;
using Wism.Client.Modules.Infos;
using Wism.Client.Modules.Profiles;

namespace Wism.Client.Modules
{
    public static class ModFactory
    {
        // Module info
        private static IList<ArmyInfo> armyInfos;
        private static IList<TerrainInfo> terrainInfos;
        private static IList<ClanInfo> clanInfos;
        private static IList<ClanTerrainModifierInfo> clanTerrainMappingInfos;
        private static IList<CityInfo> cityInfos;
        private static IList<LocationInfo> locationInfos;
        private static IList<ArtifactInfo> artifactInfos;

        private static IList<string> heroNames;
        private static IRecruitHeroStrategy recruitHeroStrategy;

        public static string ModPath { get; set; } = "mod";
        public static string WorldPath { get; set; } = "Illuria";
        public static string WorldsPath { get; set; } = "Worlds";
        public static string HeroPath { get; set; } = "Hero.json";
        public static IList<string> ActiveFeaturePackIds { get; set; } = new List<string>();

        public static void ResetCache()
        {
            armyInfos = null;
            terrainInfos = null;
            clanInfos = null;
            clanTerrainMappingInfos = null;
            cityInfos = null;
            locationInfos = null;
            artifactInfos = null;
            heroNames = null;
            recruitHeroStrategy = null;
        }

        public static IList<T> LoadModFiles<T>(string path)
        {
            // Load JSON file containing mod object array
            object obj;
            using (var ms = File.OpenRead(path))
            {
                var serializer = new DataContractJsonSerializer(typeof(T[]), new DataContractJsonSerializerSettings
                {
                    // Army terrain overrides use named JSON properties rather than Key/Value arrays.
                    UseSimpleDictionaryFormat = typeof(T) == typeof(ArmyInfo)
                });
                obj = serializer.ReadObject(ms);
            }

            // Convert to T array
            var infos = obj as T[];
            if (infos == null || infos.Length == 0)
            {
                Log.WriteLine(Log.TraceLevel.Critical, "Could not load mod file as '{0}' from '{1}'", infos.GetType(),
                    path);
            }

            return infos.ToList();
        }

        /// <summary>
        ///     Load the hero recruiting strategy.
        /// </summary>
        /// <returns>Recruiting strategy for heros</returns>
        public static IRecruitHeroStrategy LoadRecruitHeroStrategy(string path)
        {
            if (recruitHeroStrategy == null)
            {
                // Load JSON file containing strategy info
                string assemblyName;
                string typeName;
                using (var reader = File.OpenText(path))
                {
                    var jObj = (JObject)JToken.ReadFrom(new JsonTextReader(reader));
                    assemblyName = (string)jObj["RecruitingStrategy"]["AssemblyName"];
                    typeName = (string)jObj["RecruitingStrategy"]["TypeName"];
                }

                // Older data used the original assembly version. Never load code named in a pack.
                if (typeName != typeof(DefaultRecruitHeroStrategy).FullName ||
                    (assemblyName != typeof(DefaultRecruitHeroStrategy).Assembly.FullName &&
                     assemblyName != "Wism.Client.Core, Version=0.2.0.0, Culture=neutral, PublicKeyToken=null"))
                    throw new InvalidDataException("Unsupported hero recruitment strategy. Restore the original Hero.json.");
                recruitHeroStrategy = new DefaultRecruitHeroStrategy();
            }

            return recruitHeroStrategy;
        }

        /// <summary>
        ///     Load the hero names.
        /// </summary>
        /// <returns>List of hero names</returns>
        public static IList<string> LoadHeroNames(string path)
            => heroNames ??= ReadHeroNames(path);

        // A pending save may use a different campaign. Do not read or fill the live cache here.
        internal static IList<string> ReadHeroNames(string path)
        {
            using var reader = File.OpenText(path);
            using var json = new JsonTextReader(reader);
            var roster = JObject.Load(json);
            if (!(roster["HeroNames"] is JArray names) || names.Any(item => item.Type != JTokenType.String))
                throw new InvalidDataException("The campaign's hero list is invalid.");
            return names.Select(name => (string)name).ToList();
        }

        public static ClanInfo FindClanInfo(string shortName)
        {
            var infos = LoadClanInfos(ModPath);
            foreach (var info in infos)
            {
                if (info.ShortName == shortName)
                {
                    return info;
                }
            }

            return null; // ID not found
        }

        internal static IList<Artifact> LoadArtifacts(string path)
        {
            IList<Artifact> locations = new List<Artifact>();

            var infos = LoadArtifactInfos(path);
            foreach (var info in infos)
            {
                locations.Add(Artifact.Create(info));
            }

            return locations;
        }

        internal static IList<Location> LoadLocations(string path)
        {
            IList<Location> locations = new List<Location>();

            var infos = LoadLocationInfos(path);
            foreach (var info in infos)
            {
                locations.Add(Location.Create(info));
            }

            return locations;
        }

        internal static IList<City> LoadCities(string path)
        {
            IList<City> cities = new List<City>();

            var infos = LoadCityInfos(path);
            foreach (var info in infos)
            {
                cities.Add(City.Create(info));
            }

            return cities;
        }

        public static IList<Clan> LoadClans(string path)
        {
            var filePath = System.IO.Path.Combine(path, ClanInfo.FileName);
            clanInfos = LoadModFiles<ClanInfo>(filePath);

            var clans = new List<Clan>();
            foreach (var ci in clanInfos)
            {
                var clan = Clan.Create(ci);
                var terrainModifiers = LoadClanTerrainMappingInfos(path);
                foreach (var modifier in terrainModifiers)
                {
                    if (modifier.ClanName == clan.ShortName)
                    {
                        clan.AddTerrainModifier(modifier);
                    }
                }

                clans.Add(clan);
            }

            return clans;
        }

        public static List<ArmyInfo> FindSpecialArmyInfos()
        {
            return ((List<ArmyInfo>)armyInfos).FindAll(ai => ai.IsSpecial);
        }

        public static ArmyInfo FindArmyInfo(string shortName)
        {
            var infos = LoadArmyInfos(ModPath);
            foreach (var info in infos)
            {
                if (info.ShortName == shortName)
                {
                    return info;
                }
            }

            return null; // ID not found
        }

        public static TerrainInfo FindTerrainInfo(string shortName)
        {
            var infos = LoadTerrainInfos(ModPath);
            foreach (var info in infos)
            {
                if (info.ShortName == shortName)
                {
                    return info;
                }
            }

            return null; // ID not found
        }

        public static CityInfo FindCityInfo(string shortName)
        {
            var infos = LoadCityInfos(ModPath);
            foreach (var info in infos)
            {
                if (info.ShortName == shortName)
                {
                    return info;
                }
            }

            return null; // ID not found
        }

        public static LocationInfo FindLocationInfo(string shortName)
        {
            var infos = LoadLocationInfos(ModPath);
            foreach (var info in infos)
            {
                if (info.ShortName == shortName)
                {
                    return info;
                }
            }

            return null; // ID not found
        }

        public static ArtifactInfo FindArtifactInfo(string shortName)
        {
            var scoped = loadScopeDepth > 0;
            var infos = scoped ? LoadScopedArtifactInfos(ModPath) : LoadArtifactInfos(ModPath);
            foreach (var info in infos)
            {
                if (info.ShortName == shortName)
                {
                    // Scoped lists are shared, so hand out a fresh copy as an unscoped parse would.
                    return scoped ? info.CloneInfo() : info;
                }
            }

            return null; // ID not found
        }

        public static IList<ClanTerrainModifierInfo> FindClanTerrainMappingInfos(string clanName)
        {
            IList<ClanTerrainModifierInfo> terrainModifiers = new List<ClanTerrainModifierInfo>();

            var infos = LoadClanTerrainMappingInfos(ModPath);
            foreach (var info in infos)
            {
                if (info.ClanName == clanName)
                {
                    terrainModifiers.Add(info);
                }
            }

            return terrainModifiers;
        }

        // First mapping for the clan and terrain, in mod-file order; 0 when none.
        public static int FindClanTerrainModifier(string clanName, string terrainName)
        {
            var infos = clanTerrainMappingInfos ?? LoadClanTerrainMappingInfos(ModPath);
            // Per-thread memo, rebuilt whenever the loaded mapping list instance changes.
            if (!ReferenceEquals(clanTerrainModifierCacheSource, infos) || clanTerrainModifierCache == null)
            {
                clanTerrainModifierCache = new Dictionary<(string, string), int>();
                clanTerrainModifierCacheSource = infos;
            }

            var key = (clanName, terrainName);
            if (clanTerrainModifierCache.TryGetValue(key, out var cached))
            {
                return cached;
            }

            var modifier = 0;
            for (var i = 0; i < infos.Count; i++)
            {
                var info = infos[i];
                if (info.ClanName == clanName && info.TerrainName == terrainName)
                {
                    modifier = info.Modifier;
                    break;
                }
            }

            clanTerrainModifierCache[key] = modifier;
            return modifier;
        }

        [System.ThreadStatic] private static Dictionary<(string, string), int> clanTerrainModifierCache;
        [System.ThreadStatic] private static IList<ClanTerrainModifierInfo> clanTerrainModifierCacheSource;

        public static IList<Army> LoadArmies(string path)
        {
            IList<Army> armies = new List<Army>();

            var infos = LoadArmyInfos(path);
            foreach (var info in infos)
            {
                armies.Add(ArmyFactory.CreateArmy(info));
            }

            return armies;
        }

        public static IList<ArmyInfo> LoadArmyInfos(string path)
        {
            var filePath = System.IO.Path.Combine(path, ArmyInfo.FileName);
            if (armyInfos == null)
            {
                armyInfos = LoadModFiles<ArmyInfo>(filePath);
                ModOverlayApplicator.ApplyArmyOverlays(armyInfos, path, ActiveFeaturePackIds);
            }

            return armyInfos;
        }

        public static IList<ClanInfo> LoadClanInfos(string path)
        {
            var filePath = System.IO.Path.Combine(path, ClanInfo.FileName);
            if (clanInfos == null)
            {
                clanInfos = LoadModFiles<ClanInfo>(filePath);
                ModOverlayApplicator.ApplyClanOverlays(clanInfos, path, ActiveFeaturePackIds);
            }

            return clanInfos;
        }

        public static IList<TerrainInfo> LoadTerrainInfos(string path)
        {
            var filePath = System.IO.Path.Combine(path, TerrainInfo.FileName);
            if (terrainInfos == null)
            {
                terrainInfos = LoadModFiles<TerrainInfo>(filePath);
            }

            return terrainInfos;
        }

        public static IList<Terrain> LoadTerrains(string path)
        {
            var filePath = System.IO.Path.Combine(path, TerrainInfo.FileName);
            var terrains = new List<Terrain>();

            var modInfos = LoadModFiles<TerrainInfo>(filePath);
            foreach (var info in modInfos)
            {
                terrains.Add(Terrain.Create(info));
            }

            return terrains;
        }

        public static IList<ClanTerrainModifierInfo> LoadClanTerrainMappingInfos(string path)
        {
            var filePath = System.IO.Path.Combine(path, ClanTerrainModifierInfo.FileName);
            if (clanTerrainMappingInfos == null)
            {
                clanTerrainMappingInfos = LoadModFiles<ClanTerrainModifierInfo>(filePath);
            }

            return clanTerrainMappingInfos;
        }

        public static IList<CityInfo> LoadCityInfos(string path)
        {
            var filePath = System.IO.Path.Combine(path, CityInfo.FileName);
            cityInfos = LoadModFiles<CityInfo>(filePath);

            return cityInfos;
        }

        public static IList<LocationInfo> LoadLocationInfos(string path)
        {
            var filePath = System.IO.Path.Combine(path, LocationInfo.FileName);
            locationInfos = LoadModFiles<LocationInfo>(filePath);

            return locationInfos;
        }

        // A snapshot load resolves one artifact info per artifact and artifact boon; without the scope each
        // lookup re-reads and re-parses the artifact mod file. The scope is per thread and per load.
        [System.ThreadStatic] private static int loadScopeDepth;
        [System.ThreadStatic] private static Dictionary<string, IList<ArtifactInfo>> scopedArtifactInfos;
        [System.ThreadStatic] internal static int ArtifactInfoFileReadsOnThread;

        internal static void EnterLoadScope()
        {
            loadScopeDepth++;
        }

        internal static void ExitLoadScope()
        {
            if (--loadScopeDepth == 0)
            {
                scopedArtifactInfos = null;
            }
        }

        private static IList<ArtifactInfo> LoadScopedArtifactInfos(string path)
        {
            var key = path + "\n" + string.Join("\n", ActiveFeaturePackIds ?? new List<string>());
            scopedArtifactInfos = scopedArtifactInfos ?? new Dictionary<string, IList<ArtifactInfo>>();
            if (!scopedArtifactInfos.TryGetValue(key, out var infos))
            {
                infos = LoadArtifactInfos(path);
                scopedArtifactInfos[key] = infos;
            }

            return infos;
        }

        private static IList<ArtifactInfo> LoadArtifactInfos(string path)
        {
            ArtifactInfoFileReadsOnThread++;
            var filePath = System.IO.Path.Combine(path, ArtifactInfo.FileName);
            artifactInfos = LoadModFiles<ArtifactInfo>(filePath);
            ModOverlayApplicator.ApplyArtifactOverlays(artifactInfos, path, ActiveFeaturePackIds);

            return artifactInfos;
        }
    }
}
