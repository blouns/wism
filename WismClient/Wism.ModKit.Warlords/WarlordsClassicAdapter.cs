using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace Wism.ModKit.Warlords
{
    /// <summary>
    ///     Public adapter policy: how decoded Warlords codes map to WISM stable ids, plus WISM manual-derived
    ///     defaults for values the install has no decoded table for. It carries no game text, art or map data.
    /// </summary>
    public sealed class WarlordsClassicAdapter
    {
        public const string ResourceName = "Wism.ModKit.Warlords.Adapter.warlords-classic-adapter.json";

        private WarlordsClassicAdapter(JObject root)
        {
            this.Root = root;
            this.TerrainByMapWord = ((JObject)root["terrainByMapWord"]).Properties()
                .ToDictionary(p => System.Convert.ToInt32(p.Name, 16), p => (string)p.Value);
            this.SiteAnchorWord = System.Convert.ToInt32((string)root["siteAnchorWord"], 16);
            this.SiteAnchorTerrainOverrides = root["siteAnchorTerrainOverrides"] is JObject overrides
                ? overrides.Properties().ToDictionary(p => p.Name, p => (string)p.Value)
                : new Dictionary<string, string>();
            this.ClanIds = root["clans"].ToDictionary(c => (int)c["slot"], c => (string)c["id"]);
            this.ClanManual = root["clans"].ToDictionary(c => (int)c["slot"], c => (JObject)c["manual"]);
            this.NeutralClanId = (string)root["neutralClan"]["id"];
            this.NeutralClanManual = (JObject)root["neutralClan"]["manual"];
            this.ArmyIds = root["armies"].ToDictionary(a => (int)a["type"], a => (string)a["id"]);
            this.ArmyManual = root["armies"].ToDictionary(a => (int)a["type"], a => (JObject)a["manual"]);
            this.ProductionSlotArmyTypes = root["productionSlotArmyTypes"].Select(v => (int)v).ToArray();
            this.LocationKinds = ((JObject)root["locationKinds"]).Properties()
                .ToDictionary(p => int.Parse(p.Name), p => ((string)p.Value["kind"], (string)p.Value["terrain"]));
            this.ItemBonusTypes = ((JObject)root["itemBonusTypes"]).Properties()
                .ToDictionary(p => int.Parse(p.Name), p => (string)p.Value);
        }

        public JObject Root { get; }
        public IReadOnlyDictionary<int, string> TerrainByMapWord { get; }
        public int SiteAnchorWord { get; }

        /// <summary>Hand-reviewed terrain for specific site-anchor cells, keyed "x,y".</summary>
        public IReadOnlyDictionary<string, string> SiteAnchorTerrainOverrides { get; }
        public IReadOnlyDictionary<int, string> ClanIds { get; }
        public IReadOnlyDictionary<int, JObject> ClanManual { get; }
        public string NeutralClanId { get; }
        public JObject NeutralClanManual { get; }
        public IReadOnlyDictionary<int, string> ArmyIds { get; }
        public IReadOnlyDictionary<int, JObject> ArmyManual { get; }
        public int[] ProductionSlotArmyTypes { get; }
        public IReadOnlyDictionary<int, (string Kind, string Terrain)> LocationKinds { get; }
        public IReadOnlyDictionary<int, string> ItemBonusTypes { get; }
        public JArray ManualTerrain => (JArray)this.Root["manualFiles"]["terrain"];
        public JArray ManualClanTerrainModifiers => (JArray)this.Root["manualFiles"]["clanTerrainModifiers"];
        public JObject HeroRecruitingStrategy => (JObject)this.Root["manualFiles"]["heroRecruitingStrategy"];

        public static WarlordsClassicAdapter LoadDefault()
        {
            using (var stream = typeof(WarlordsClassicAdapter).Assembly.GetManifestResourceStream(ResourceName))
            using (var reader = new StreamReader(stream))
            {
                return Parse(reader.ReadToEnd());
            }
        }

        public static WarlordsClassicAdapter Parse(string json)
        {
            return new WarlordsClassicAdapter(JObject.Parse(json));
        }
    }
}
