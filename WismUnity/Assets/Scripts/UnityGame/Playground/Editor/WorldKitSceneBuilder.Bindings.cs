using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Assets.Scripts.Editors;
using Assets.Scripts.Managers;
using Assets.Scripts.Tiles;
using Assets.Scripts.UnityGame.Mapping;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Tilemaps;
using Wism.Client.Modules.Profiles;
using Wism.Client.Modules.Worlds;

namespace WismUnity.Playground
{
    public static partial class WorldKitSceneBuilder
    {
        // This path consumes an already validated game-coordinate world. The
        // older import path converts top-down authoring coordinates instead.
        public static void BuildBoundSceneFromCommandLine()
        {
            var args = Environment.GetCommandLineArgs();
            BuildBoundScene(ReadArg(args, "modRoot", null), ReadArg(args, "bindings", null),
                ReadArg(args, "scene", null));
        }

        public static void BuildBoundScene(string modRoot, string bindingsPath, string output)
        {
            var spec = JObject.Parse(File.ReadAllText(bindingsPath), new JsonLoadSettings
            {
                DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
            });
            var world = spec.Value<string>("world");
            if (spec.Value<int>("schemaVersion") != 1 || spec.Value<string>("coordinates") != "game" ||
                string.IsNullOrWhiteSpace(world) || world.Any(c => !char.IsLetterOrDigit(c) && c != '-' && c != '_'))
                throw new InvalidDataException("Expected binding schema 1, game coordinates and a world ID.");

            if (string.IsNullOrWhiteSpace(modRoot) ||
                JObject.Parse(File.ReadAllText(Path.Combine(modRoot, "modroot.json"))).Value<string>("id") != spec.Value<string>("rootId") ||
                string.IsNullOrWhiteSpace(spec.Value<string>("rootId")))
                throw new InvalidDataException("The requested root does not match the binding manifest.");

            if (output != $"Assets/Scenes/{world}.unity" || File.Exists(output) || File.Exists(output + ".meta"))
                throw new IOException("Choose a new scene in Assets/Scenes named after the world.");

            var profile = spec.Value<string>("profileId");
            if (string.IsNullOrWhiteSpace(profile) || profile.Any(c => !char.IsLetterOrDigit(c) && c != '-' && c != '_'))
                throw new InvalidDataException("Expected a profile ID.");

            var selection = ModKitSelectionService.VerifySelection(modRoot, profile, null, world);
            if (!selection.IsGreen || selection.Selection == null || selection.Selection.World != world ||
                selection.Selection.ModRootId != spec.Value<string>("rootId") ||
                string.IsNullOrWhiteSpace(selection.Selection.ContentFingerprint) ||
                selection.Selection.ContentFingerprint != spec.Value<string>("contentFingerprint") ||
                selection.Selection.PackIds?.Length > 0)
                throw new InvalidDataException("Verify the named base profile and regenerate its bindings.");

            var validation = WorldKitValidator.ValidateModRoot(modRoot, world);
            if (!validation.IsValid)
                throw new InvalidDataException($"World validation failed with {validation.IssueCount} issues.");
            var folder = Path.Combine(modRoot, "Worlds", world);
            var tiles = LoadMapTiles(Path.Combine(folder, "Map.json"));
            var cities = LoadRecords(Path.Combine(folder, "City.json"));
            var locations = GetUnityVisibleLocations(LoadRecords(Path.Combine(folder, "Location.json")));
            if (LoadOptionalRecords(Path.Combine(folder, "SiteAnchor.json")).Count != 0)
                throw new InvalidDataException("Named site overlays require a compatible scene adapter.");

            var width = ComputeMapWidth(tiles);
            var height = ComputeMapHeight(tiles);
            WorldSceneLayout.Validate(tiles, cities, locations, width, height);
            for (var i = 0; i < SceneManager.sceneCount; i++)
            {
                var open = SceneManager.GetSceneAt(i);
                if (open.isLoaded && open.GetRootGameObjects().SelectMany(Flatten).Any(go =>
                    go.name == "Cities" || go.name == "Locations" || go.name == "WorldTilemap"))
                    throw new InvalidOperationException("Close other world scenes before building.");
            }
            var bindings = new SceneBindings(spec, modRoot, tiles, cities, locations);
            var source = AssetDatabase.GetAssetPath(bindings.Template);
            if (SceneManager.GetSceneByPath(source).isLoaded)
                throw new InvalidOperationException("Close the template scene before building.");

            // Save a new scene only after all required references resolve. No
            // edits to build settings, the template or the player's open scenes.
            var scene = EditorSceneManager.OpenScene(source, OpenSceneMode.Additive);
            try
            {
                var map = FindWorldTilemap(scene);
                ConfigureGeneratedContainers(scene, cities.Count, locations.Count);
                ClearEditorTileCaches();
                bindings.Apply(scene);
                NormalizeGeneratedScene(scene, map, world, width, height);
                PaintTerrain(map, tiles, height, bindings);
                RebuildCityObjects(scene, map, cities, height, bindings);
                RebuildLocationObjects(scene, map, locations, height, bindings);
                ConfigureGeneratedContainers(scene, cities.Count, locations.Count);
                FindRoot(scene, "Cities").GetComponent<CityContainer>().BoundNames =
                    cities.Select(c => c.Value<string>("ShortName")).ToArray();
                FindRoot(scene, "Locations").GetComponent<LocationContainer>().BoundNames =
                    locations.Select(c => c.Value<string>("ShortName")).ToArray();
                if (!EditorSceneManager.SaveScene(scene, output, true))
                    throw new IOException("Could not save generated scene: " + output);
            }
            finally
            {
                EditorSceneManager.CloseScene(scene, true);
                ClearEditorTileCaches();
            }
        }

        sealed class SceneBindings
        {
            public readonly SceneAsset Template;
            public readonly Dictionary<string, TileBase> Tiles = new Dictionary<string, TileBase>();
            public readonly Dictionary<string, CityTile> Cities = new Dictionary<string, CityTile>();
            public readonly Dictionary<string, GameObject> Markers = new Dictionary<string, GameObject>();
            readonly Dictionary<string, GameObject> prefabs = new Dictionary<string, GameObject>();
            readonly string[] clans;
            readonly string[] units;
            readonly GameObject tower;

            public SceneBindings(JObject spec, string root, IReadOnlyList<JObject> tiles,
                IReadOnlyList<JObject> cities, IReadOnlyList<JObject> sites)
            {
                var assets = spec["assets"] as JObject ?? throw new InvalidDataException("Missing assets");
                T Resolve<T>(string key) where T : UnityEngine.Object
                {
                    var path = assets.Value<string>(key);
                    if (string.IsNullOrWhiteSpace(path) || !path.StartsWith("Assets/", StringComparison.Ordinal) ||
                        path.Contains("\\") || path.Split('/').Any(s => s == "." || s == ".." || s.Length == 0))
                        throw new InvalidDataException("Missing or invalid project asset: " + key);
                    var value = AssetDatabase.LoadAssetAtPath<T>(path);
                    if (value == null) throw new InvalidDataException($"Cannot load {key} as {typeof(T).Name}: {path}");
                    return value;
                }

                GameObject SpritePrefab(string id)
                {
                    var prefab = Resolve<GameObject>(id);
                    var renderer = prefab.GetComponent<SpriteRenderer>();
                    if (renderer == null || renderer.sprite == null)
                        throw new InvalidDataException("Missing prefab sprite for " + id);
                    return prefab;
                }

                Template = Resolve<SceneAsset>("template");
                tower = SpritePrefab("tower");
                if (tower.GetComponent<TowerOwnershipVisual>() == null)
                    throw new InvalidDataException("The tower prefab needs ownership visuals.");
                foreach (var id in tiles.Select(t => t.Value<string>("TerrainShortName")).Distinct())
                {
                    var tile = Resolve<TileBase>("terrain/" + id);
                    if (tile.name.IndexOf(id, StringComparison.OrdinalIgnoreCase) < 0)
                        throw new InvalidDataException("Terrain asset name must include " + id);
                    Tiles.Add(id, tile);
                }
                Tiles["Ruins"] = Resolve<RuinsTile>("terrain/Ruins");
                Markers.Add("City", Resolve<GameObject>("marker/City"));
                foreach (var id in sites.Select(ResolveLocationVisualTerrain).Distinct())
                {
                    Markers.Add(id, Resolve<GameObject>("marker/" + id));
                    if (!Tiles.ContainsKey(id)) Tiles.Add(id, Resolve<TileBase>("terrain/" + id));
                }
                string[] Names(string file) => LoadRecords(Path.Combine(root, file))
                    .Select(item => item.Value<string>("ShortName")).ToArray();
                var catalog = LoadRecords(Path.Combine(root, "Clan.json"));
                clans = catalog.Select(c => c.Value<string>("ShortName")).ToArray();
                if (catalog.Any(c => !string.IsNullOrWhiteSpace(c.Value<string>("VisualClanName")) &&
                    c.Value<string>("VisualClanName") != c.Value<string>("ShortName")))
                    throw new InvalidDataException("Explicit scene bindings require matching identity and art keys.");
                units = Names("Army.json");
                foreach (var clan in clans)
                {
                    var city = Resolve<CityTile>("city/" + clan);
                    if (city.name.IndexOf(clan, StringComparison.OrdinalIgnoreCase) < 0 ||
                        city.name.IndexOf("Castle", StringComparison.OrdinalIgnoreCase) < 0)
                        throw new InvalidDataException("City asset name must include " + clan);
                    var sprites = new SerializedObject(city).FindProperty("citySprites");
                    if (sprites == null || sprites.arraySize < 4 ||
                        Enumerable.Range(0, 4).Any(i => sprites.GetArrayElementAtIndex(i).objectReferenceValue == null))
                        throw new InvalidDataException("Expected four city quadrant sprites for " + clan);
                    Cities.Add(clan, city);
                    foreach (var unit in units)
                        prefabs.Add(clan + "/" + unit, SpritePrefab("army/" + clan + "/" + unit));
                    for (var i = 1; i <= 8; i++)
                    {
                        var flag = SpritePrefab($"flag/{clan}/{i}");
                        if (flag.GetComponent<ArmyFlagSize>() == null)
                            throw new InvalidDataException("Missing flag size component for " + clan);
                        prefabs.Add(clan + "/flag/" + i, flag);
                    }
                }
                if (!Cities.ContainsKey("Neutral") || cities.Any(c => !Cities.ContainsKey(c.Value<string>("ClanName") ?? "Neutral")))
                    throw new InvalidDataException("Missing city owner binding.");
            }

            public void Apply(Scene scene)
            {
                SerializedObject Manager<T>() where T : Component => new SerializedObject(scene.GetRootGameObjects()
                    .SelectMany(go => go.GetComponentsInChildren<T>(true)).Single());

                void Bind(SerializedObject target, string field, string[] names)
                {
                    var layout = target.FindProperty(field);
                    var rows = layout.FindPropertyRelative("rows");
                    rows.arraySize = layout.FindPropertyRelative("count").intValue = clans.Length;
                    for (var i = 0; i < clans.Length; i++)
                    {
                        var row = rows.GetArrayElementAtIndex(i);
                        row.FindPropertyRelative("name").stringValue = clans[i];
                        var keys = row.FindPropertyRelative("rowNames");
                        var objects = row.FindPropertyRelative("row");
                        keys.arraySize = objects.arraySize = row.FindPropertyRelative("count").intValue = names.Length;
                        for (var j = 0; j < names.Length; j++)
                        {
                            keys.GetArrayElementAtIndex(j).stringValue = names[j];
                            objects.GetArrayElementAtIndex(j).objectReferenceValue = prefabs[clans[i] + "/" + names[j]];
                        }
                    }
                    target.ApplyModifiedPropertiesWithoutUndo();
                }
                var armies = Manager<ArmyManager>();
                armies.FindProperty("towerPrefab").objectReferenceValue = tower;
                Bind(armies, "armiesByClan", units);
                Bind(Manager<FlagManager>(), "flagsByClan", Enumerable.Range(1,8).Select(n => "flag/" + n).ToArray());
                var manager = Manager<CityManager>();
                var array = manager.FindProperty("cityTiles");
                array.arraySize = clans.Length;
                for (var i = 0; i < clans.Length; i++)
                    array.GetArrayElementAtIndex(i).objectReferenceValue = Cities[clans[i]];
                manager.FindProperty("neutralCityTile").objectReferenceValue = Cities["Neutral"];
                manager.FindProperty("ruinsTile").objectReferenceValue = Tiles["Ruins"];
                manager.ApplyModifiedPropertiesWithoutUndo();
            }
        }
    }
}
