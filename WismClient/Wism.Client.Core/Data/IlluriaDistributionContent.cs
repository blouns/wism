using System;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using Wism.Client.Modules.Profiles;

namespace Wism.Client.Data
{
    public static class IlluriaDistributionContent
    {
        private const string ProfileJson = @"{""schemaVersion"":1,""id"":""classic-warlords"",""version"":""1.0.0"",""minWismVersion"":""0.1.0"",""displayName"":""Classic Warlords"",""baseWorld"":""Illuria"",""modeId"":""classic"",""enabledPacks"":[],""modRoot"":""mod"",""unityScene"":""Assets/Scenes/Illuria.unity"",""launch"":{""world"":""Illuria"",""seed"":1990,""clans"":8,""maxTurns"":0,""scenario"":""standard""}}" + "\n";
        private static readonly string[] DataFiles =
        {
            "Army.json", "Artifact.json", "Clan.json", "ClanTerrainModifier.json", "Hero.json", "Terrain.json",
            "Worlds/Illuria/City.json", "Worlds/Illuria/Location.json",
            "Worlds/Illuria/Map.json", "Worlds/Illuria/SiteAnchor.json"
        };

        public static void CopyTo(string sourceRoot, string destinationRoot)
        {
            if (Directory.Exists(destinationRoot) || File.Exists(destinationRoot))
                throw new IOException("Distribution content destination must be new.");
            var profile = JObject.Parse(File.ReadAllText(Path.Combine(sourceRoot, "Profiles/classic-warlords/profile.json")));
            if (!(profile["enabledPacks"] is JArray))
                throw new InvalidDataException("Expected explicit profile pack list.");
            profile["enabledPacks"] = new JArray();
            if (!JToken.DeepEquals(profile, JObject.Parse(ProfileJson)))
                throw new InvalidDataException("Distribution profile changed; review its exact compatibility fingerprint.");
            foreach (var relative in DataFiles)
            {
                var source = Path.Combine(sourceRoot, relative);
                if (!File.Exists(source)) throw new FileNotFoundException("Required Illuria content absent.", source);
            }
            foreach (var relative in DataFiles)
            {
                var target = Path.Combine(destinationRoot, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.Copy(Path.Combine(sourceRoot, relative), target);
            }
            var profilePath = Path.Combine(destinationRoot, "Profiles/classic-warlords/profile.json");
            Directory.CreateDirectory(Path.GetDirectoryName(profilePath));
            File.WriteAllText(profilePath, ProfileJson, new UTF8Encoding(false));
            var selection = ModKitSelectionService.VerifySavedSelection(destinationRoot, null);
            if (selection.Selection.ContentFingerprint != SupportedSaveCompatibility.IlluriaOnlyFingerprint ||
                !ModKitValidator.ValidateModRoot(destinationRoot).IsValid)
                throw new InvalidDataException("Illuria-only distribution fingerprint or content validation failed.");
        }
    }
}
