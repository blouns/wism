using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Assets.Scripts.Editors;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Tilemaps;

namespace WismUnity.Playground
{
    public static partial class WorldKitSceneBuilder
    {
        // Deliberately not a full scene rebuild: preserve all unrelated scene objects.
        private sealed class SiteMove
        {
            public string Name, Kind;
            public Vector2Int From, To;
            public SiteMove(string name, string kind, int ox, int oy, int x, int y)
            { Name = name; Kind = kind; From = new Vector2Int(ox, oy); To = new Vector2Int(x, y); }
        }

        private static readonly SiteMove[] IlluriaSiteMoves = {
            new SiteMove("SeeroftheRiver", "Sage", 72, 57, 45, 30),
            new SiteMove("TempleofEmrik", "Temple", 102, 1, 72, 57),
            new SiteMove("GoldenLibrary", "Library", 11, 117, 102, 1),
            new SiteMove("GreatLibrary", "Library", 38, 93, 11, 117),
            new SiteMove("TempleofMiridine", "Temple", 74, 147, 38, 93)
        };

        public static void RepairIlluriaNamedSitesFromCommandLine()
        {
            var args = Environment.GetCommandLineArgs();
            var output = ReadArg(args, "out", string.Empty);
            try
            {
                if (!Application.isBatchMode || string.IsNullOrEmpty(output) || !Path.IsPathRooted(output) ||
                    !Directory.Exists(Path.GetDirectoryName(output)) || File.Exists(output))
                    throw new InvalidOperationException("Use an owned batch editor and a fresh absolute output path in an existing directory.");
                var mode = ReadArg(args, "mode", "verify");
                if (mode != "repair" && mode != "verify") throw new ArgumentException("mode must be repair or verify");
                var proof = RepairIlluriaSites(mode == "repair");
                File.WriteAllText(output, proof.ToString());
                EditorApplication.Exit(0);
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                // Do not overwrite an earlier receipt, even after a failed invocation.
                if (Path.IsPathRooted(output) && Directory.Exists(Path.GetDirectoryName(output)) && !File.Exists(output))
                    File.WriteAllText(output, new JObject { ["Status"] = "Failed", ["Error"] = ex.ToString() }.ToString());
                EditorApplication.Exit(1);
            }
        }

        private static JObject RepairIlluriaSites(bool apply)
        {
            const string scenePath = "Assets/Scenes/Illuria.unity";
            var root = Path.Combine(PluginWorldsRoot, "Illuria");
            var pluginText = File.ReadAllText(Path.Combine(root, "Location.json"));
            var coreText = File.ReadAllText("../WismClient/Wism.Client.Core/mod/Worlds/Illuria/Location.json");
            if (!JToken.DeepEquals(JToken.Parse(coreText), JToken.Parse(pluginText)))
                throw new InvalidDataException("Core and plugin location catalogs differ");
            var records = LoadRecords(Path.Combine(root, "Location.json"));
            if (records.Count != 40) throw new InvalidDataException("Expected the unchanged 40-record catalog");
            foreach (var move in IlluriaSiteMoves)
            {
                var record = records.Single(r => r.Value<string>("ShortName") == move.Name);
                if (record.Value<int>("X") != move.To.x || record.Value<int>("Y") != move.To.y ||
                    record.Value<string>("Kind") != move.Kind || ResolveLocationVisualTerrain(record) != move.Kind)
                    throw new InvalidDataException("Apply the reviewed data correction first: " + move.Name);
            }
            if (records.GroupBy(r => r.Value<string>("ShortName")).Any(g => g.Count() != 1) ||
                records.GroupBy(r => (r.Value<int>("X"), r.Value<int>("Y"))).Any(g => g.Count() != 1))
                throw new InvalidDataException("Duplicate catalog identity or position");
            var baseTiles = LoadMapTiles(Path.Combine(root, "Map.json"));
            if (ComputeMapWidth(baseTiles) != 109 || ComputeMapHeight(baseTiles) != 156)
                throw new InvalidDataException("Unexpected map dimensions");
            var vacatedBase = baseTiles.Single(t => t.Value<int>("X") == 74 && t.Value<int>("Y") == 147);
            if (vacatedBase.Value<string>("TerrainShortName") != "Grass")
                throw new InvalidDataException("Unexpected vacated-site base terrain");

            var scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
            try
            {
                var map = FindWorldTilemap(scene);
                var container = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<LocationContainer>(true)).Single();
                if (container.ImportLocationsFromTilemap || container.Reset)
                    throw new InvalidOperationException("Automatic marker generation must be disabled");
                var entries = container.GetComponentsInChildren<LocationEntry>(true);
                if (entries.Length != GetUnityVisibleLocations(records).Count ||
                    entries.GroupBy(e => e.locationShortName).Any(g => g.Count() != 1))
                    throw new InvalidDataException("Scene marker inventory mismatch");
                var allTransforms = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<Transform>(true)).ToArray();
                var transformPositions = allTransforms.ToDictionary(t => t, t => t.position);
                var assets = LoadTileAssets();
                foreach (var key in new[] { "Grass", "Sage", "Temple", "Library" })
                    if (!assets.ContainsKey(key)) throw new InvalidDataException("Missing tile asset " + key);
                var desired = IlluriaSiteMoves.ToDictionary(m => SiteCell(m.To), m => assets[m.Kind]);
                desired.Add(new Vector3Int(74, 8, 0), assets["Grass"]);
                var previous = new Dictionary<Vector3Int, TileBase> {
                    [new Vector3Int(45,125,0)] = assets["Grass"], [new Vector3Int(72,98,0)] = assets["Sage"],
                    [new Vector3Int(102,154,0)] = assets["Temple"], [new Vector3Int(11,38,0)] = assets["Library"],
                    [new Vector3Int(38,62,0)] = assets["Library"], [new Vector3Int(74,8,0)] = assets["Temple"]
                };
                foreach (var pair in desired)
                    if (map.GetTile(pair.Key) != pair.Value && map.GetTile(pair.Key) != previous[pair.Key])
                        throw new InvalidDataException("Unexpected tile at " + pair.Key);
                foreach (var move in IlluriaSiteMoves)
                {
                    var entry = entries.Single(e => e.locationShortName == move.Name);
                    if (!PositionMatches(entry.transform.position, GetCellCenter(map, SiteCell(move.From))) &&
                        !PositionMatches(entry.transform.position, GetCellCenter(map, SiteCell(move.To))))
                        throw new InvalidDataException("Unexpected marker position " + move.Name);
                }
                var bounds = map.cellBounds;
                var beforeTiles = map.GetTilesBlock(bounds);
                var moved = IlluriaSiteMoves.Count(m => !PositionMatches(entries.Single(e => e.locationShortName == m.Name).transform.position, GetCellCenter(map, SiteCell(m.To))));
                var painted = desired.Count(p => map.GetTile(p.Key) != p.Value);
                if (!apply && (moved != 0 || painted != 0)) throw new InvalidDataException("Five-site repair is not installed");
                if (apply)
                {
                    foreach (var move in IlluriaSiteMoves)
                    {
                        var entry = entries.Single(e => e.locationShortName == move.Name);
                        var center = GetCellCenter(map, SiteCell(move.To));
                        if (!PositionMatches(entry.transform.position, center))
                        {
                            entry.transform.position = center;
                            PrefabUtility.RecordPrefabInstancePropertyModifications(entry.transform);
                        }
                    }
                    ClearEditorTileCaches();
                    foreach (var pair in desired)
                        if (map.GetTile(pair.Key) != pair.Value) map.SetTile(pair.Key, pair.Value);
                }
                // Assert the entire tile/transform scope before saving, not just the changed cells.
                var afterTiles = map.GetTilesBlock(bounds);
                var i = 0;
                foreach (var cell in bounds.allPositionsWithin)
                {
                    if (!desired.ContainsKey(cell) && beforeTiles[i] != afterTiles[i])
                        throw new InvalidOperationException("Unrelated tile changed at " + cell);
                    i++;
                }
                foreach (var pair in desired)
                    if (map.GetTile(pair.Key) != pair.Value || map.GetSprite(pair.Key) == null)
                        throw new InvalidOperationException("Tile or sprite verification failed at " + pair.Key);
                var changedTransforms = IlluriaSiteMoves.Select(m => entries.Single(e => e.locationShortName == m.Name).transform).ToHashSet();
                var afterTransforms = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<Transform>(true)).ToArray();
                if (!new HashSet<Transform>(allTransforms).SetEquals(afterTransforms))
                    throw new InvalidOperationException("Scene object inventory changed");
                foreach (var pair in transformPositions)
                    if (!changedTransforms.Contains(pair.Key) && pair.Key.position != pair.Value)
                        throw new InvalidOperationException("Unrelated transform changed");
                foreach (var move in IlluriaSiteMoves)
                    if (!PositionMatches(entries.Single(e => e.locationShortName == move.Name).transform.position, GetCellCenter(map, SiteCell(move.To))))
                        throw new InvalidOperationException("Marker verification failed " + move.Name);
                if (apply && (moved != 0 || painted != 0))
                {
                    EditorSceneManager.MarkSceneDirty(scene);
                    if (!EditorSceneManager.SaveScene(scene, scenePath)) throw new IOException("Scene save failed");
                }
                return new JObject { ["Status"] = "Passed", ["Mode"] = apply ? "repair" : "verify",
                    ["MovedMarkers"] = moved, ["PaintedTiles"] = painted, ["AllowedCells"] = 6,
                    ["MarkerInventory"] = entries.Length, ["UnrelatedTilesAndTransformsUnchanged"] = true,
                    ["Saved"] = apply && (moved != 0 || painted != 0) };
            }
            finally { EditorSceneManager.CloseScene(scene, true); }
        }

        private static Vector3Int SiteCell(Vector2Int authored) => new Vector3Int(authored.x, ToUnityY(authored.y, 156), 0);
    }
}
