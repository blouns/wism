using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Assets.Scripts;
using Assets.Scripts.Editors;
using Assets.Scripts.Managers;
using Assets.Scripts.Tiles;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Tilemaps;
using UnityEngine.UI;

namespace WismUnity.Playground
{
    public static partial class WorldKitSceneBuilder
    {
        const string SourceScenePath = "Assets/Scenes/Mini-Illuria.unity";
        const string PluginWorldsRoot = "Assets/Plugins/WismClient/Mods/Worlds";
        const string CityMarkerPrefabPath = "Assets/Prefab/Editor/City.prefab";
        const string LibraryMarkerPrefabPath = "Assets/Prefab/Editor/Library.prefab";
        const string RuinsMarkerPrefabPath = "Assets/Prefab/Editor/Ruins.prefab";
        const string SageMarkerPrefabPath = "Assets/Prefab/Editor/Sage.prefab";
        const string TempleMarkerPrefabPath = "Assets/Prefab/Editor/Temple.prefab";
        const string TombMarkerPrefabPath = "Assets/Prefab/Editor/Tomb.prefab";
        const string TowerMarkerPrefabPath = "Assets/Prefab/Editor/Tower.prefab";

        [MenuItem("WISM/World Kit/Build Near-Illuria Scene")]
        public static void BuildNearIlluriaScene()
        {
            BuildWorldScene("Near-Illuria", "Assets/Scenes/Near-Illuria.unity", true);
        }

        public static void BuildNearIlluriaSceneFromCommandLine()
        {
            RunCommandLine("Near-Illuria", "Assets/Scenes/Near-Illuria.unity");
        }

        [MenuItem("WISM/World Kit/Build Illuria Scene")]
        public static void BuildIlluriaScene()
        {
            BuildWorldScene("Illuria", "Assets/Scenes/Illuria.unity", true);
        }

        public static void BuildIlluriaSceneFromCommandLine()
        {
            RunCommandLine("Illuria", "Assets/Scenes/Illuria.unity");
        }

        public static void BuildWorldSceneFromCommandLine()
        {
            var args = Environment.GetCommandLineArgs();
            var world = ReadArg(args, "world", "Illuria");
            var scene = ReadArg(args, "scene", $"Assets/Scenes/{world}.unity");
            RunCommandLine(world, scene);
        }

        public static void VerifyWorldSceneFromCommandLine()
        {
            var args = Environment.GetCommandLineArgs();
            var world = ReadArg(args, "world", "Illuria");
            var scene = ReadArg(args, "scene", $"Assets/Scenes/{world}.unity");
            var output = ReadArg(args, "out", $"artifacts/world-kit/{world.ToLowerInvariant()}-scene-proof.json");

            try
            {
                var proof = VerifyWorldScene(world, scene);
                var outputDirectory = Path.GetDirectoryName(output);
                if (!string.IsNullOrWhiteSpace(outputDirectory))
                {
                    Directory.CreateDirectory(outputDirectory);
                }

                File.WriteAllText(output, proof.ToString(), Encoding.UTF8);
                Debug.Log($"Wrote WISM world scene proof at {output}");
                EditorApplication.Exit(proof.Value<string>("status") == "Passed" ? 0 : 1);
            }
            catch (Exception ex)
            {
                Debug.LogError(ex);
                EditorApplication.Exit(1);
            }
        }

        public static void CaptureWorldSceneFromCommandLine()
        {
            var args = Environment.GetCommandLineArgs();
            var world = ReadArg(args, "world", "Illuria");
            var scene = ReadArg(args, "scene", $"Assets/Scenes/{world}.unity");
            var png = ReadArg(args, "png", $"artifacts/world-kit/{world.ToLowerInvariant()}-scene-capture.png");
            var manifest = ReadArg(args, "manifest", $"artifacts/world-kit/{world.ToLowerInvariant()}-scene-capture.json");
            var pixelsPerCell = ReadIntArg(args, "pixelsPerCell", 8);

            try
            {
                var proof = CaptureWorldScene(world, scene, png, pixelsPerCell);
                WriteJson(manifest, proof);
                Debug.Log($"Wrote WISM world scene capture at {png}");
                Debug.Log($"Wrote WISM world scene capture manifest at {manifest}");
                EditorApplication.Exit(proof.Value<string>("status") == "Passed" ? 0 : 1);
            }
            catch (Exception ex)
            {
                Debug.LogError(ex);
                EditorApplication.Exit(1);
            }
        }

        static void RunCommandLine(string world, string scene)
        {
            try
            {
                BuildWorldScene(world, scene, false);
            }
            catch (Exception ex)
            {
                Debug.LogError(ex);
                EditorApplication.Exit(1);
                return;
            }

            EditorApplication.Exit(0);
        }

        static void BuildWorldScene(string world, string targetScenePath, bool interactive)
        {
            if (!File.Exists(SourceScenePath))
            {
                throw new FileNotFoundException("Source scene was not found.", SourceScenePath);
            }

            if (interactive && File.Exists(targetScenePath))
            {
                var replace = EditorUtility.DisplayDialog(
                    $"Build {world} Scene",
                    $"Replace the generated {world} scene?",
                    "Replace",
                    "Cancel");
                if (!replace)
                {
                    return;
                }
            }

            AssetDatabase.CopyAsset(SourceScenePath, targetScenePath);
            AssetDatabase.ImportAsset(targetScenePath);
            var scene = EditorSceneManager.OpenScene(targetScenePath, OpenSceneMode.Additive);
            try
            {
                var tilemap = FindWorldTilemap(scene);
                var worldRoot = Path.Combine(PluginWorldsRoot, world);
                var tiles = LoadMapTiles(Path.Combine(worldRoot, "Map.json"));
                var cities = LoadRecords(Path.Combine(worldRoot, "City.json"));
                var locations = LoadRecords(Path.Combine(worldRoot, "Location.json"));
                var siteAnchors = LoadOptionalRecords(Path.Combine(worldRoot, "SiteAnchor.json"));

                var visibleLocations = GetUnityVisibleLocations(locations);
                var mapWidth = ComputeMapWidth(tiles);
                var mapHeight = ComputeMapHeight(tiles);
                ConfigureGeneratedContainers(scene, cities.Count, visibleLocations.Count);
                NormalizeGeneratedScene(scene, tilemap, world, mapWidth, mapHeight);
                ClearEditorTileCaches();
                PaintTerrain(tilemap, tiles, mapHeight);
                NormalizeRoadSquares(tilemap);
                RebuildCityObjects(scene, tilemap, cities, mapHeight);
                RebuildLocationObjects(scene, tilemap, visibleLocations, mapHeight);
                RebuildSiteAnchorObjects(scene, siteAnchors, mapHeight);
                EnsureBuildSettings(targetScenePath);

                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene, targetScenePath);
                AssetDatabase.SaveAssets();
                Debug.Log($"Built WISM world kit scene at {targetScenePath}");
            }
            finally
            {
                if (!interactive)
                {
                    EditorSceneManager.CloseScene(scene, true);
                }
            }
        }

        static JObject VerifyWorldScene(string world, string scenePath)
        {
            if (!File.Exists(scenePath))
            {
                throw new FileNotFoundException("Scene was not found.", scenePath);
            }

            var scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
            try
            {
                var tilemap = FindWorldTilemap(scene);
                var worldRoot = Path.Combine(PluginWorldsRoot, world);
                var tiles = LoadMapTiles(Path.Combine(worldRoot, "Map.json"));
                var cities = LoadRecords(Path.Combine(worldRoot, "City.json"));
                var locations = LoadRecords(Path.Combine(worldRoot, "Location.json"));
                var siteAnchors = LoadOptionalRecords(Path.Combine(worldRoot, "SiteAnchor.json"));
                var visibleLocations = GetUnityVisibleLocations(locations);
                ConfigureGeneratedContainers(scene, cities.Count, visibleLocations.Count);
                ClearEditorTileCaches();
                var bounds = tilemap.cellBounds;
                var tileBlocks = tilemap.GetTilesBlock(bounds);
                var populatedTiles = tileBlocks.Count(tile => tile != null);
                var cityContainer = FindRoot(scene, "Cities");
                var locationContainer = FindRoot(scene, "Locations");
                var siteAnchorContainer = FindOrCreateRoot(scene, "SiteAnchors");
                var cityEntries = GetDirectChildComponents<CityEntry>(cityContainer)
                    .Where(entry => !string.IsNullOrWhiteSpace(entry.cityShortName))
                    .ToArray();
                var locationEntries = GetDirectChildComponents<LocationEntry>(locationContainer)
                    .Where(entry => !string.IsNullOrWhiteSpace(entry.locationShortName))
                    .ToArray();
                var siteAnchorEntries = GetDirectChildComponents<IlluriaSiteAnchorEntry>(siteAnchorContainer)
                    .Where(entry => !string.IsNullOrWhiteSpace(entry.siteAnchorId))
                    .ToArray();
                var expectedCityNames = cities
                    .Select(city => city.Value<string>("ShortName"))
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var expectedLocationNames = visibleLocations
                    .Select(location => location.Value<string>("ShortName"))
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var expectedSiteAnchorIds = siteAnchors
                    .Select(anchor => anchor.Value<string>("AnchorId"))
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var sceneCityNames = cityEntries
                    .Select(entry => entry.cityShortName)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var sceneLocationNames = locationEntries
                    .Select(entry => entry.locationShortName)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var sceneSiteAnchorIds = siteAnchorEntries
                    .Select(entry => entry.siteAnchorId)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                var mapWidth = ComputeMapWidth(tiles);
                var mapHeight = ComputeMapHeight(tiles);
                var grid = scene.GetRootGameObjects()
                    .FirstOrDefault(go => string.Equals(go.name, "Grid", StringComparison.OrdinalIgnoreCase));

                var checks = new JArray();
                var issues = new JArray();
                AddSceneCheck(bounds.xMin == 0 && bounds.yMin == 0, checks, issues, "Tilemap origin is 0,0.", $"Tilemap origin is {bounds.xMin},{bounds.yMin}.");
                AddSceneCheck(bounds.size.x == 109 && bounds.size.y == 156, checks, issues, "Tilemap bounds are 109x156.", $"Tilemap bounds are {bounds.size.x}x{bounds.size.y}.");
                AddSceneCheck(populatedTiles == tiles.Count, checks, issues, $"Tilemap has {tiles.Count} populated tiles.", $"Tilemap has {populatedTiles}/{tiles.Count} populated tiles.");
                AddSceneCheck(cityEntries.Length == cities.Count, checks, issues, $"Scene has {cities.Count} city markers.", $"Scene has {cityEntries.Length}/{cities.Count} city markers.");
                AddSceneCheck(locationEntries.Length == visibleLocations.Count, checks, issues, $"Scene has {visibleLocations.Count} location markers.", $"Scene has {locationEntries.Length}/{visibleLocations.Count} location markers.");
                AddSceneCheck(siteAnchorEntries.Length == siteAnchors.Count, checks, issues, $"Scene has {siteAnchors.Count} structural site anchor markers.", $"Scene has {siteAnchorEntries.Length}/{siteAnchors.Count} structural site anchor markers.");
                AddSceneCheck(sceneCityNames.SetEquals(expectedCityNames), checks, issues, "Scene city marker names match MOD data.", "Scene city marker names do not match MOD data.");
                AddSceneCheck(sceneLocationNames.SetEquals(expectedLocationNames), checks, issues, "Scene location marker names match MOD data.", "Scene location marker names do not match MOD data.");
                AddSceneCheck(sceneSiteAnchorIds.SetEquals(expectedSiteAnchorIds), checks, issues, "Scene site anchor marker ids match MOD data.", "Scene site anchor marker ids do not match MOD data.");
                AddSceneCheck(FindSceneGameObjects(scene, "Cities").Count == 1, checks, issues, "Scene has one Cities container.", $"Scene has {FindSceneGameObjects(scene, "Cities").Count} Cities containers.");
                AddSceneCheck(FindSceneGameObjects(scene, "Locations").Count == 1, checks, issues, "Scene has one Locations container.", $"Scene has {FindSceneGameObjects(scene, "Locations").Count} Locations containers.");
                AddSceneCheck(cityContainer.GetComponent<CityContainer>() != null, checks, issues, "Cities container has CityContainer settings.", "Cities container is missing CityContainer settings.");
                AddSceneCheck(locationContainer.GetComponent<LocationContainer>() != null, checks, issues, "Locations container has LocationContainer settings.", "Locations container is missing LocationContainer settings.");
                AddSceneCheck(CityMarkersAreRuntimeReady(cityEntries), checks, issues, "City markers have City tag, CityEntry, and SpriteRenderer.", "One or more city markers are missing City tag, CityEntry, or SpriteRenderer.");
                AddSceneCheck(LocationMarkersAreRuntimeReady(locationEntries), checks, issues, "Location markers have Location tag, LocationEntry, and SpriteRenderer.", "One or more location markers are missing Location tag, LocationEntry, or SpriteRenderer.");
                AddSceneCheck(grid == null || IsZeroTransform(grid.transform), checks, issues, "Generated Grid transform is normalized.", "Generated Grid transform is not normalized; copied scene offset is still present.");
                AddSceneCheck(IsZeroLocalTransform(tilemap.transform), checks, issues, "Generated WorldTilemap local transform is normalized.", "Generated WorldTilemap local transform is not normalized.");
                AddSceneCheck(CityMarkerPositionsMatch(cityEntries, cities, mapHeight), checks, issues, "Scene city marker positions match flipped MOD coordinates.", "Scene city marker positions do not match flipped MOD coordinates.");
                AddSceneCheck(LocationMarkerPositionsMatch(locationEntries, visibleLocations, mapHeight), checks, issues, "Scene location marker positions match flipped MOD coordinates.", "Scene location marker positions do not match flipped MOD coordinates.");
                AddSceneCheck(SiteAnchorPositionsMatch(siteAnchorEntries, siteAnchors, mapHeight), checks, issues, "Scene site anchor marker positions match flipped MOD coordinates.", "Scene site anchor marker positions do not match flipped MOD coordinates.");
                AddSceneCheck(CityFootprintsArePainted(tilemap, cities, mapHeight), checks, issues, "City markers line up with painted 2x2 city footprints.", "One or more city markers do not line up with painted 2x2 city footprints.");
                AddSceneCheck(LocationTilesArePainted(tilemap, visibleLocations, mapHeight), checks, issues, "Location markers line up with painted location tiles.", "One or more location markers do not line up with painted location tiles.");
                AddSceneCheck(CountRoadSquareBlocks(tilemap) == 0, checks, issues, "Generated roads contain no 2x2 square blocks.", $"Generated roads contain {CountRoadSquareBlocks(tilemap)} 2x2 square block(s).");
                AddSceneCheck(
                    MinimapCameraMatchesMap(scene, mapWidth, mapHeight),
                    checks,
                    issues,
                    "Minimap camera frames the full generated world.",
                    "Minimap camera does not frame the full generated world.");
                AddSceneCheck(
                    MinimapUiMatchesMap(scene, mapWidth, mapHeight),
                    checks,
                    issues,
                    "Minimap UI image, click rect, and viewport marker use production map geometry.",
                    "Minimap UI image, click rect, or viewport marker does not match production map geometry.");
                AddSceneCheck(
                    SceneUsesGeneratedWorldDefaults(scene, world),
                    checks,
                    issues,
                    "Scene GameManager and UnityGameFactory use generated world defaults.",
                    "Scene GameManager or UnityGameFactory still points at stale world/mod defaults.");

                return new JObject
                {
                    ["schemaVersion"] = "wism.unity.world-scene-proof.v1",
                    ["generatedAtUtc"] = DateTime.UtcNow.ToString("O"),
                    ["status"] = issues.Count == 0 ? "Passed" : "Failed",
                    ["world"] = world,
                    ["scene"] = scenePath,
                    ["tilemap"] = new JObject
                    {
                        ["originX"] = bounds.xMin,
                        ["originY"] = bounds.yMin,
                        ["width"] = bounds.size.x,
                        ["height"] = bounds.size.y,
                        ["populatedTiles"] = populatedTiles,
                        ["expectedTiles"] = tiles.Count
                    },
                    ["objects"] = new JObject
                    {
                        ["cityMarkers"] = cityEntries.Length,
                        ["expectedCities"] = cities.Count,
                        ["locationMarkers"] = locationEntries.Length,
                        ["expectedLocations"] = visibleLocations.Count,
                        ["siteAnchorMarkers"] = siteAnchorEntries.Length,
                        ["expectedSiteAnchors"] = siteAnchors.Count
                    },
                    ["minimap"] = GetMinimapProof(scene, mapWidth, mapHeight),
                    ["minimapUi"] = GetMinimapUiProof(scene, mapWidth, mapHeight),
                    ["checks"] = checks,
                    ["issues"] = issues
                };
            }
            finally
            {
                EditorSceneManager.CloseScene(scene, true);
            }
        }

        static JObject CaptureWorldScene(string world, string scenePath, string pngPath, int pixelsPerCell)
        {
            if (!File.Exists(scenePath))
            {
                throw new FileNotFoundException("Scene was not found.", scenePath);
            }

            if (pixelsPerCell <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(pixelsPerCell), "Pixels per cell must be positive.");
            }

            var scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Additive);
            Camera camera = null;
            RenderTexture target = null;
            Texture2D image = null;
            GameObject cameraObject = null;
            try
            {
                var tilemap = FindWorldTilemap(scene);
                var bounds = tilemap.cellBounds;
                var renderBounds = GetRenderBounds(tilemap);
                var width = bounds.size.x * pixelsPerCell;
                var height = bounds.size.y * pixelsPerCell;
                if (width <= 0 || height <= 0)
                {
                    throw new InvalidOperationException($"Scene tilemap bounds are invalid: {bounds.size.x}x{bounds.size.y}.");
                }

                cameraObject = new GameObject("World Kit Capture Camera");
                SceneManager.MoveGameObjectToScene(cameraObject, scene);
                camera = cameraObject.AddComponent<Camera>();
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.black;
                camera.orthographic = true;
                camera.aspect = (float)width / height;
                camera.orthographicSize = Mathf.Max(renderBounds.extents.y, renderBounds.extents.x / camera.aspect);
                camera.nearClipPlane = 0.1f;
                camera.farClipPlane = 100f;
                camera.transform.position = new Vector3(renderBounds.center.x, renderBounds.center.y, -10f);

                target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
                camera.targetTexture = target;
                camera.Render();

                RenderTexture.active = target;
                image = new Texture2D(width, height, TextureFormat.RGBA32, false);
                image.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                image.Apply();

                var directory = Path.GetDirectoryName(pngPath);
                if (!string.IsNullOrWhiteSpace(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                File.WriteAllBytes(pngPath, image.EncodeToPNG());

                var fileInfo = new FileInfo(pngPath);
                return new JObject
                {
                    ["schemaVersion"] = "wism.unity.world-scene-capture.v1",
                    ["generatedAtUtc"] = DateTime.UtcNow.ToString("O"),
                    ["status"] = fileInfo.Exists && fileInfo.Length > 0 ? "Passed" : "Failed",
                    ["world"] = world,
                    ["scene"] = scenePath,
                    ["png"] = pngPath,
                    ["pngBytes"] = fileInfo.Exists ? fileInfo.Length : 0,
                    ["pixelsPerCell"] = pixelsPerCell,
                    ["image"] = new JObject
                    {
                        ["width"] = width,
                        ["height"] = height
                    },
                    ["tilemap"] = new JObject
                    {
                        ["originX"] = bounds.xMin,
                        ["originY"] = bounds.yMin,
                        ["width"] = bounds.size.x,
                        ["height"] = bounds.size.y
                    },
                    ["renderBounds"] = new JObject
                    {
                        ["centerX"] = renderBounds.center.x,
                        ["centerY"] = renderBounds.center.y,
                        ["width"] = renderBounds.size.x,
                        ["height"] = renderBounds.size.y
                    }
                };
            }
            finally
            {
                RenderTexture.active = null;
                if (target != null)
                {
                    target.Release();
                    UnityEngine.Object.DestroyImmediate(target);
                }

                if (image != null)
                {
                    UnityEngine.Object.DestroyImmediate(image);
                }

                if (cameraObject != null)
                {
                    UnityEngine.Object.DestroyImmediate(cameraObject);
                }

                EditorSceneManager.CloseScene(scene, true);
            }
        }

        static Bounds GetRenderBounds(Tilemap tilemap)
        {
            var renderer = tilemap.GetComponent<Renderer>();
            if (renderer != null && renderer.bounds.size.x > 0f && renderer.bounds.size.y > 0f)
            {
                return renderer.bounds;
            }

            var bounds = tilemap.cellBounds;
            return new Bounds(
                new Vector3(bounds.xMin + bounds.size.x / 2f, bounds.yMin + bounds.size.y / 2f, 0f),
                new Vector3(bounds.size.x, bounds.size.y, 1f));
        }

        static Tilemap FindWorldTilemap(Scene scene)
        {
            var tilemap = scene.GetRootGameObjects()
                .SelectMany(Flatten)
                .Where(go => go.CompareTag("WorldTilemap") || string.Equals(go.name, "WorldTilemap", StringComparison.OrdinalIgnoreCase))
                .Select(go => go.GetComponent<Tilemap>())
                .FirstOrDefault(component => component != null);

            if (tilemap == null)
            {
                throw new InvalidOperationException("Could not find WorldTilemap in generated scene.");
            }

            return tilemap;
        }

        static void PaintTerrain(Tilemap tilemap, IReadOnlyList<JObject> tiles, int mapHeight, SceneBindings bindings = null)
        {
            tilemap.ClearAllTiles();
            var tileAssets = bindings?.Tiles ?? LoadTileAssets();
            foreach (var tile in tiles)
            {
                var terrain = tile.Value<string>("TerrainShortName") ?? "Grass";
                if (!tileAssets.TryGetValue(terrain, out var tileAsset))
                {
                    tileAsset = tileAssets["Grass"];
                }

                tilemap.SetTile(new Vector3Int(tile.Value<int>("X"), bindings == null ? ToUnityY(tile.Value<int>("Y"), mapHeight) : tile.Value<int>("Y"), 0), tileAsset);
            }

            tilemap.CompressBounds();
            tilemap.RefreshAllTiles();
        }

        static void NormalizeRoadSquares(Tilemap tilemap)
        {
            var tileAssets = LoadTileAssets();
            if (!tileAssets.TryGetValue("Road", out var roadTile) || !tileAssets.TryGetValue("Grass", out var grassTile))
            {
                return;
            }

            var guard = 0;
            while (guard++ < 256)
            {
                var cleared = false;
                var bounds = tilemap.cellBounds;
                for (var x = bounds.xMin; x < bounds.xMax - 1; x++)
                {
                    for (var y = bounds.yMin; y < bounds.yMax - 1; y++)
                    {
                        if (!IsRoadSquareBlock(tilemap, roadTile, x, y))
                        {
                            continue;
                        }

                        tilemap.SetTile(FindRoadSquareCellToClear(tilemap, roadTile, x, y), grassTile);
                        cleared = true;
                    }
                }

                if (!cleared)
                {
                    break;
                }
            }
        }

        static int CountRoadSquareBlocks(Tilemap tilemap)
        {
            var tileAssets = LoadTileAssets();
            if (!tileAssets.TryGetValue("Road", out var roadTile))
            {
                return 0;
            }

            var count = 0;
            var bounds = tilemap.cellBounds;
            for (var x = bounds.xMin; x < bounds.xMax - 1; x++)
            {
                for (var y = bounds.yMin; y < bounds.yMax - 1; y++)
                {
                    if (IsRoadSquareBlock(tilemap, roadTile, x, y))
                    {
                        count++;
                    }
                }
            }

            return count;
        }

        static bool IsRoadSquareBlock(Tilemap tilemap, TileBase roadTile, int x, int y)
        {
            return tilemap.GetTile(new Vector3Int(x, y, 0)) == roadTile &&
                   tilemap.GetTile(new Vector3Int(x + 1, y, 0)) == roadTile &&
                   tilemap.GetTile(new Vector3Int(x, y + 1, 0)) == roadTile &&
                   tilemap.GetTile(new Vector3Int(x + 1, y + 1, 0)) == roadTile;
        }

        static Vector3Int FindRoadSquareCellToClear(Tilemap tilemap, TileBase roadTile, int x, int y)
        {
            var cells = new[]
            {
                new Vector3Int(x, y, 0),
                new Vector3Int(x + 1, y, 0),
                new Vector3Int(x, y + 1, 0),
                new Vector3Int(x + 1, y + 1, 0)
            };

            return cells
                .OrderBy(cell => CountExternalRoadNeighbors(tilemap, roadTile, cell, x, y))
                .ThenByDescending(cell => cell.y)
                .ThenByDescending(cell => cell.x)
                .First();
        }

        static int CountExternalRoadNeighbors(Tilemap tilemap, TileBase roadTile, Vector3Int cell, int squareX, int squareY)
        {
            var count = 0;
            foreach (var neighbor in new[]
            {
                new Vector3Int(cell.x - 1, cell.y, cell.z),
                new Vector3Int(cell.x + 1, cell.y, cell.z),
                new Vector3Int(cell.x, cell.y - 1, cell.z),
                new Vector3Int(cell.x, cell.y + 1, cell.z)
            })
            {
                if (neighbor.x >= squareX && neighbor.x <= squareX + 1 && neighbor.y >= squareY && neighbor.y <= squareY + 1)
                {
                    continue;
                }

                if (tilemap.GetTile(neighbor) == roadTile)
                {
                    count++;
                }
            }

            return count;
        }
        static void RebuildCityObjects(Scene scene, Tilemap tilemap, IReadOnlyList<JObject> cities, int mapHeight, SceneBindings bindings = null)
        {
            var container = EnsureSceneContainer<CityContainer>(scene, "Cities");
            ClearChildren(container);
            var tileAssets = bindings?.Tiles ?? LoadTileAssets();
            var markerPrefab = bindings == null ? GetCityMarkerPrefab(container) : bindings.Markers["City"];

            foreach (var city in cities)
            {
                var x = city.Value<int>("X");
                var y = bindings == null ? ToUnityY(city.Value<int>("Y"), mapHeight) : city.Value<int>("Y");
                var clan = city.Value<string>("ClanName") ?? "Neutral";
                var shortName = city.Value<string>("ShortName") ?? "City";
                var cityTile = bindings == null ? FindCityTile(tileAssets, clan) : bindings.Cities[clan];
                tilemap.SetTile(new Vector3Int(x, y, 0), cityTile);
                tilemap.SetTile(new Vector3Int(x, y - 1, 0), cityTile);
                tilemap.SetTile(new Vector3Int(x + 1, y, 0), cityTile);
                tilemap.SetTile(new Vector3Int(x + 1, y - 1, 0), cityTile);

                var go = InstantiateMarker(markerPrefab, scene, container.transform, shortName);
                go.tag = "City";
                go.transform.position = GetCityFootprintCenter(tilemap, x, y);
                go.transform.localScale = new Vector3(2f, 2f, 1f);
                EnsureComponent<CityEntry>(go).cityShortName = shortName;
                EnsureComponent<SpriteRenderer>(go);
            }
        }

        static void RebuildLocationObjects(Scene scene, Tilemap tilemap, IReadOnlyList<JObject> locations, int mapHeight, SceneBindings bindings = null)
        {
            var container = EnsureSceneContainer<LocationContainer>(scene, "Locations");
            ClearChildren(container);
            var tileAssets = bindings?.Tiles ?? LoadTileAssets();
            foreach (var location in locations)
            {
                var x = location.Value<int>("X");
                var y = bindings == null ? ToUnityY(location.Value<int>("Y"), mapHeight) : location.Value<int>("Y");
                var shortName = location.Value<string>("ShortName") ?? "Location";
                var visualTerrain = ResolveLocationVisualTerrain(location);
                if (tileAssets.TryGetValue(visualTerrain, out var tileAsset))
                {
                    tilemap.SetTile(new Vector3Int(x, y, 0), tileAsset);
                }

                var go = InstantiateMarker(bindings == null ? GetLocationMarkerPrefab(visualTerrain) : bindings.Markers[visualTerrain], scene, container.transform, shortName);
                go.tag = "Location";
                go.transform.position = GetCellCenter(tilemap, new Vector3Int(x, y, 0));
                go.transform.localScale = Vector3.one;
                EnsureComponent<LocationEntry>(go).locationShortName = shortName;
                EnsureComponent<SpriteRenderer>(go);
            }
        }

        static void RebuildSiteAnchorObjects(Scene scene, IReadOnlyList<JObject> siteAnchors, int mapHeight)
        {
            var container = FindOrCreateRoot(scene, "SiteAnchors");
            ClearChildren(container);

            foreach (var anchor in siteAnchors)
            {
                var x = anchor.Value<int>("X");
                var y = ToUnityY(anchor.Value<int>("Y"), mapHeight);
                var anchorId = anchor.Value<string>("AnchorId") ?? anchor.Value<string>("ShortName") ?? "SiteAnchor";
                var go = new GameObject(anchorId);
                go.transform.SetParent(container.transform, false);
                go.transform.position = new Vector3(x, y, 0);
                go.transform.localScale = Vector3.one;

                var entry = go.AddComponent<IlluriaSiteAnchorEntry>();
                entry.siteAnchorId = anchorId;
                entry.mapByteOffset = anchor.Value<int?>("MapByteOffset") ?? 0;
                entry.rawWord = anchor.Value<string>("SourceRawWord") ?? string.Empty;
                entry.lowByte = anchor.Value<int?>("SourceRawLowByte") ?? 0;
                entry.highByte = anchor.Value<int?>("SourceRawHighByte") ?? 0;
                entry.terrain = anchor.Value<string>("Terrain") ?? string.Empty;
                entry.sourceNote = anchor.Value<string>("SourceNote") ?? string.Empty;
            }
        }

        static bool CityMarkerPositionsMatch(IEnumerable<CityEntry> entries, IReadOnlyList<JObject> cities, int mapHeight)
        {
            var expected = cities
                .Where(city => !string.IsNullOrWhiteSpace(city.Value<string>("ShortName")))
                .ToDictionary(
                    city => city.Value<string>("ShortName"),
                    city => GetCityFootprintCenter(city.Value<int>("X"), ToUnityY(city.Value<int>("Y"), mapHeight)),
                    StringComparer.OrdinalIgnoreCase);

            return entries.All(entry =>
                expected.TryGetValue(entry.cityShortName, out var position) &&
                PositionMatches(entry.transform.position, position));
        }

        static bool LocationMarkerPositionsMatch(IEnumerable<LocationEntry> entries, IReadOnlyList<JObject> locations, int mapHeight)
        {
            var expected = locations
                .Where(location => !string.IsNullOrWhiteSpace(location.Value<string>("ShortName")))
                .ToDictionary(
                    location => location.Value<string>("ShortName"),
                    location => new Vector2(location.Value<int>("X") + 0.5f, ToUnityY(location.Value<int>("Y"), mapHeight) + 0.5f),
                    StringComparer.OrdinalIgnoreCase);

            return entries.All(entry =>
                expected.TryGetValue(entry.locationShortName, out var position) &&
                PositionMatches(entry.transform.position, position));
        }

        static bool SiteAnchorPositionsMatch(IEnumerable<IlluriaSiteAnchorEntry> entries, IReadOnlyList<JObject> siteAnchors, int mapHeight)
        {
            var expected = siteAnchors
                .Where(anchor => !string.IsNullOrWhiteSpace(anchor.Value<string>("AnchorId")))
                .ToDictionary(
                    anchor => anchor.Value<string>("AnchorId"),
                    anchor => new Vector2(anchor.Value<int>("X"), ToUnityY(anchor.Value<int>("Y"), mapHeight)),
                    StringComparer.OrdinalIgnoreCase);

            return entries.All(entry =>
                expected.TryGetValue(entry.siteAnchorId, out var position) &&
                PositionMatches(entry.transform.position, position));
        }

        static bool CityMarkersAreRuntimeReady(IEnumerable<CityEntry> entries)
        {
            return entries.All(entry =>
                entry.CompareTag("City") &&
                entry.GetComponent<CityEntry>() != null &&
                entry.GetComponent<SpriteRenderer>() != null);
        }

        static bool LocationMarkersAreRuntimeReady(IEnumerable<LocationEntry> entries)
        {
            return entries.All(entry =>
                entry.CompareTag("Location") &&
                entry.GetComponent<LocationEntry>() != null &&
                entry.GetComponent<SpriteRenderer>() != null);
        }

        static bool CityFootprintsArePainted(Tilemap tilemap, IReadOnlyList<JObject> cities, int mapHeight)
        {
            return cities.All(city =>
            {
                var x = city.Value<int>("X");
                var y = ToUnityY(city.Value<int>("Y"), mapHeight);
                return tilemap.GetTile(new Vector3Int(x, y, 0)) is CityTile &&
                       tilemap.GetTile(new Vector3Int(x + 1, y, 0)) is CityTile &&
                       tilemap.GetTile(new Vector3Int(x, y - 1, 0)) is CityTile &&
                       tilemap.GetTile(new Vector3Int(x + 1, y - 1, 0)) is CityTile;
            });
        }

        static bool LocationTilesArePainted(Tilemap tilemap, IReadOnlyList<JObject> locations, int mapHeight)
        {
            return locations.All(location =>
            {
                var visualTerrain = ResolveLocationVisualTerrain(location);
                var tile = tilemap.GetTile(new Vector3Int(location.Value<int>("X"), ToUnityY(location.Value<int>("Y"), mapHeight), 0));
                return IsExpectedLocationTile(tile, visualTerrain);
            });
        }

        static bool MinimapCameraMatchesMap(Scene scene, int mapWidth, int mapHeight)
        {
            var camera = FindMinimapCamera(scene);
            if (camera == null || mapWidth <= 0 || mapHeight <= 0)
            {
                return false;
            }

            var aspect = GetMinimapCameraAspect(camera);
            var expectedSize = Mathf.Max(mapHeight / 2f, (mapWidth / 2f) / aspect);
            return Mathf.Abs(camera.orthographicSize - expectedSize) <= 0.01f &&
                   Mathf.Abs(camera.transform.position.x - mapWidth / 2f) <= 0.01f &&
                   Mathf.Abs(camera.transform.position.y - mapHeight / 2f) <= 0.01f;
        }

        static JObject GetMinimapProof(Scene scene, int mapWidth, int mapHeight)
        {
            var camera = FindMinimapCamera(scene);
            if (camera == null)
            {
                return new JObject
                {
                    ["cameraFound"] = false,
                    ["expectedWidth"] = mapWidth,
                    ["expectedHeight"] = mapHeight
                };
            }

            return new JObject
            {
                ["cameraFound"] = true,
                ["expectedWidth"] = mapWidth,
                ["expectedHeight"] = mapHeight,
                ["orthographicSize"] = camera.orthographicSize,
                ["positionX"] = camera.transform.position.x,
                ["positionY"] = camera.transform.position.y,
                ["targetTextureWidth"] = camera.targetTexture != null ? camera.targetTexture.width : 0,
                ["targetTextureHeight"] = camera.targetTexture != null ? camera.targetTexture.height : 0
            };
        }

        static bool MinimapUiMatchesMap(Scene scene, int mapWidth, int mapHeight)
        {
            var ui = GetMinimapUi(scene);
            if (ui.Panel == null || ui.Map == null || ui.Crosshairs == null || mapWidth <= 0 || mapHeight <= 0)
            {
                return false;
            }

            var expectedAspect = mapWidth / (float)mapHeight;
            var rawImage = ui.Map.GetComponent<RawImage>();
            var crosshairParent = ui.Crosshairs.transform.parent as RectTransform;
            return RectAspectMatches(ui.Map, expectedAspect) &&
                   ui.Panel.rect.width > ui.Map.rect.width &&
                   ui.Panel.rect.height > ui.Map.rect.height &&
                   Mathf.Abs(ui.Map.anchoredPosition.x) <= 0.01f &&
                   Mathf.Abs(ui.Map.anchoredPosition.y) <= 0.01f &&
                   rawImage != null &&
                   rawImage.color.a >= 0.99f &&
                   rawImage.texture is RenderTexture &&
                   RectAspectMatches(ui.Map, ((RenderTexture)rawImage.texture).width / (float)((RenderTexture)rawImage.texture).height, 0.01f) &&
                   crosshairParent == ui.Map &&
                   ui.Crosshairs.rect.width > 0f &&
                   ui.Crosshairs.rect.height > 0f;
        }

        static JObject GetMinimapUiProof(Scene scene, int mapWidth, int mapHeight)
        {
            var ui = GetMinimapUi(scene);
            var rawImage = ui.Map != null ? ui.Map.GetComponent<RawImage>() : null;
            var renderTexture = rawImage?.texture as RenderTexture;
            return new JObject
            {
                ["expectedAspect"] = mapHeight > 0 ? mapWidth / (float)mapHeight : 0f,
                ["panelFound"] = ui.Panel != null,
                ["mapFound"] = ui.Map != null,
                ["crosshairsFound"] = ui.Crosshairs != null,
                ["panelWidth"] = ui.Panel != null ? ui.Panel.rect.width : 0f,
                ["panelHeight"] = ui.Panel != null ? ui.Panel.rect.height : 0f,
                ["mapWidth"] = ui.Map != null ? ui.Map.rect.width : 0f,
                ["mapHeight"] = ui.Map != null ? ui.Map.rect.height : 0f,
                ["mapAspect"] = ui.Map != null && ui.Map.rect.height > 0f ? ui.Map.rect.width / ui.Map.rect.height : 0f,
                ["mapAlpha"] = rawImage != null ? rawImage.color.a : 0f,
                ["renderTextureWidth"] = renderTexture != null ? renderTexture.width : 0,
                ["renderTextureHeight"] = renderTexture != null ? renderTexture.height : 0,
                ["crosshairsParent"] = ui.Crosshairs?.transform.parent != null ? ui.Crosshairs.transform.parent.name : string.Empty,
                ["crosshairsWidth"] = ui.Crosshairs != null ? ui.Crosshairs.rect.width : 0f,
                ["crosshairsHeight"] = ui.Crosshairs != null ? ui.Crosshairs.rect.height : 0f
            };
        }

        static bool RectAspectMatches(RectTransform rect, float expectedAspect, float tolerance = 0.005f)
        {
            return rect != null &&
                   rect.rect.height > 0f &&
                   Mathf.Abs((rect.rect.width / rect.rect.height) - expectedAspect) <= tolerance;
        }

        static (RectTransform Panel, RectTransform Map, RectTransform Crosshairs) GetMinimapUi(Scene scene)
        {
            var panel = FindSceneGameObjects(scene, "MinimapPanel")
                .Select(go => go.GetComponent<RectTransform>())
                .FirstOrDefault(rect => rect != null);
            var map = FindSceneGameObjects(scene, "Minimap")
                .Select(go => go.GetComponent<RectTransform>())
                .FirstOrDefault(rect => rect != null);
            var crosshairs = FindSceneGameObjects(scene, "Crosshairs")
                .Select(go => go.GetComponent<RectTransform>())
                .FirstOrDefault(rect => rect != null);
            return (panel, map, crosshairs);
        }

        static bool IsExpectedLocationTile(TileBase tile, string visualTerrain)
        {
            return NormalizeLocationVisualTerrain(visualTerrain) switch
            {
                "Library" => tile is LibraryTile,
                "Sage" => tile is SageTile,
                "Temple" => tile is TempleTile,
                "Tomb" => tile is TombTile,
                "Tower" => tile != null && tile.name.IndexOf("tower", StringComparison.OrdinalIgnoreCase) >= 0,
                _ => tile is RuinsTile
            };
        }

        static bool PositionMatches(Vector3 actual, Vector2 expected)
        {
            return Mathf.Approximately(actual.x, expected.x) &&
                   Mathf.Approximately(actual.y, expected.y);
        }

        static bool IsZeroTransform(Transform transform)
        {
            return IsZeroLocalTransform(transform) &&
                   Mathf.Approximately(transform.position.x, 0f) &&
                   Mathf.Approximately(transform.position.y, 0f) &&
                   Mathf.Approximately(transform.position.z, 0f);
        }

        static bool IsZeroLocalTransform(Transform transform)
        {
            return Mathf.Approximately(transform.localPosition.x, 0f) &&
                   Mathf.Approximately(transform.localPosition.y, 0f) &&
                   Mathf.Approximately(transform.localPosition.z, 0f) &&
                   Mathf.Approximately(transform.localScale.x, 1f) &&
                   Mathf.Approximately(transform.localScale.y, 1f) &&
                   Mathf.Approximately(transform.localScale.z, 1f);
        }

        static void NormalizeGeneratedScene(Scene scene, Tilemap tilemap, string world, int mapWidth, int mapHeight)
        {
            var grid = scene.GetRootGameObjects()
                .FirstOrDefault(go => string.Equals(go.name, "Grid", StringComparison.OrdinalIgnoreCase));
            if (grid != null)
            {
                grid.transform.position = Vector3.zero;
                grid.transform.localPosition = Vector3.zero;
                grid.transform.localScale = Vector3.one;
                grid.transform.rotation = Quaternion.identity;
            }

            tilemap.transform.localPosition = Vector3.zero;
            tilemap.transform.localScale = Vector3.one;
            tilemap.transform.localRotation = Quaternion.identity;
            ConfigureMinimapCamera(scene, mapWidth, mapHeight);
            ConfigureMinimapPanel(scene, mapWidth, mapHeight);

            foreach (var gameManager in scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<GameManager>(true)))
            {
                gameManager.WorldName = world;
                gameManager.ModPath = GameManager.DefaultModPath;
            }

            foreach (var gameFactory in scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<UnityGameFactory>(true)))
            {
                gameFactory.WorldName = world;
                gameFactory.ModPath = GameManager.DefaultModPath;
            }
        }

        static bool SceneUsesGeneratedWorldDefaults(Scene scene, string world)
        {
            var gameManagers = scene.GetRootGameObjects()
                .SelectMany(root => root.GetComponentsInChildren<GameManager>(true))
                .ToArray();
            var gameFactories = scene.GetRootGameObjects()
                .SelectMany(root => root.GetComponentsInChildren<UnityGameFactory>(true))
                .ToArray();

            return gameManagers.Length > 0 &&
                   gameManagers.All(manager =>
                       string.Equals(manager.WorldName, world, StringComparison.OrdinalIgnoreCase) &&
                       string.Equals(manager.ModPath, GameManager.DefaultModPath, StringComparison.OrdinalIgnoreCase)) &&
                   gameFactories.All(factory =>
                       string.Equals(factory.WorldName, world, StringComparison.OrdinalIgnoreCase) &&
                       string.Equals(factory.ModPath, GameManager.DefaultModPath, StringComparison.OrdinalIgnoreCase));
        }

        static int ComputeMapHeight(IReadOnlyList<JObject> tiles)
        {
            return tiles.Count == 0
                ? 0
                : tiles.Max(tile => tile.Value<int>("Y")) + 1;
        }

        static int ComputeMapWidth(IReadOnlyList<JObject> tiles)
        {
            return tiles.Count == 0
                ? 0
                : tiles.Max(tile => tile.Value<int>("X")) + 1;
        }

        static int ToUnityY(int sourceY, int mapHeight)
        {
            return mapHeight - 1 - sourceY;
        }

        static Vector3 GetCellCenter(Tilemap tilemap, Vector3Int cell)
        {
            var origin = tilemap.CellToWorld(cell);
            return new Vector3(
                origin.x + tilemap.cellSize.x * 0.5f,
                origin.y + tilemap.cellSize.y * 0.5f,
                origin.z);
        }

        static Vector3 GetCityFootprintCenter(Tilemap tilemap, int x, int topY)
        {
            var origin = tilemap.CellToWorld(new Vector3Int(x, topY, 0));
            return new Vector3(
                origin.x + tilemap.cellSize.x,
                origin.y,
                origin.z);
        }

        static Vector2 GetCityFootprintCenter(int x, int topY)
        {
            return new Vector2(x + 1, topY);
        }

        static GameObject EnsureSceneContainer<T>(Scene scene, string name) where T : Component
        {
            var matches = FindSceneGameObjects(scene, name);
            foreach (var match in matches)
            {
                UnityEngine.Object.DestroyImmediate(match);
            }

            var keeper = new GameObject(name);
            SceneManager.MoveGameObjectToScene(keeper, scene);
            keeper.AddComponent<T>();
            return keeper;
        }

        static GameObject InstantiateMarker(GameObject prefab, Scene scene, Transform parent, string name)
        {
            var marker = prefab != null
                ? PrefabUtility.InstantiatePrefab(prefab, scene) as GameObject
                : new GameObject(name);

            marker ??= new GameObject(name);
            marker.name = name;
            marker.transform.SetParent(parent, false);
            return marker;
        }

        static GameObject GetCityMarkerPrefab(GameObject cityContainer)
        {
            return cityContainer.GetComponent<CityContainer>()?.CityPrefab
                ?? AssetDatabase.LoadAssetAtPath<GameObject>(CityMarkerPrefabPath);
        }

        static GameObject GetLocationMarkerPrefab(string terrain)
        {
            return NormalizeLocationVisualTerrain(terrain) switch
            {
                "Library" => AssetDatabase.LoadAssetAtPath<GameObject>(LibraryMarkerPrefabPath),
                "Sage" => AssetDatabase.LoadAssetAtPath<GameObject>(SageMarkerPrefabPath),
                "Temple" => AssetDatabase.LoadAssetAtPath<GameObject>(TempleMarkerPrefabPath),
                "Tomb" => AssetDatabase.LoadAssetAtPath<GameObject>(TombMarkerPrefabPath),
                "Tower" => AssetDatabase.LoadAssetAtPath<GameObject>(TowerMarkerPrefabPath),
                _ => AssetDatabase.LoadAssetAtPath<GameObject>(RuinsMarkerPrefabPath)
            };
        }

        static string ResolveLocationVisualTerrain(JObject location)
        {
            var visualTerrain = NormalizeLocationVisualTerrain(
                location.Value<string>("VisualTerrain") ??
                location.Value<string>("VisualClass"));
            var kindTerrain = NormalizeLocationVisualTerrain(
                location.Value<string>("Kind") ??
                location.Value<string>("Terrain"));

            if (visualTerrain == "Tower" && kindTerrain != "Tower")
            {
                return kindTerrain;
            }

            return NormalizeLocationVisualTerrain(
                location.Value<string>("VisualTerrain") ??
                location.Value<string>("VisualClass") ??
                location.Value<string>("Kind") ??
                location.Value<string>("Terrain"));
        }

        static string NormalizeLocationVisualTerrain(string terrain)
        {
            switch ((terrain ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "library":
                    return "Library";
                case "sage":
                case "sage/oracle":
                case "oracle":
                    return "Sage";
                case "temple":
                    return "Temple";
                case "tomb":
                case "tomb/crypt":
                case "crypt":
                    return "Tomb";
                case "tower":
                    return "Tower";
                case "ruins":
                case "stone/monolith":
                case "stone":
                case "monolith":
                case "throne":
                case "other ruins-family":
                    return "Ruins";
                default:
                    return "Ruins";
            }
        }

        static void ConfigureMinimapCamera(Scene scene, int mapWidth, int mapHeight)
        {
            var cameraObject = FindMinimapCamera(scene);

            if (cameraObject == null || mapWidth <= 0 || mapHeight <= 0)
            {
                return;
            }

            cameraObject.orthographic = true;
            var aspect = GetMinimapCameraAspect(cameraObject);
            cameraObject.orthographicSize = Mathf.Max(mapHeight / 2f, (mapWidth / 2f) / aspect);
            cameraObject.transform.position = new Vector3(
                mapWidth / 2f,
                mapHeight / 2f,
                cameraObject.transform.position.z);
        }

        static Camera FindMinimapCamera(Scene scene)
        {
            return scene.GetRootGameObjects()
                .SelectMany(root => root.GetComponentsInChildren<Camera>(true))
                .FirstOrDefault(camera => camera.CompareTag("MinimapCamera") || string.Equals(camera.name, "MinimapCamera", StringComparison.OrdinalIgnoreCase));
        }

        static float GetMinimapCameraAspect(Camera camera)
        {
            var aspect = camera.targetTexture != null && camera.targetTexture.height > 0
                ? camera.targetTexture.width / (float)camera.targetTexture.height
                : camera.aspect;
            return Mathf.Max(0.01f, aspect);
        }

        static void ConfigureMinimapPanel(Scene scene, int mapWidth, int mapHeight)
        {
            if (mapHeight <= 0)
            {
                return;
            }

            var mapAspect = mapWidth / (float)mapHeight;
            var ui = GetMinimapUi(scene);
            var minimapPanel = ui.Panel;
            var minimap = ui.Map;
            var crosshairs = ui.Crosshairs;
            const float frameBorder = 0.58f;

            var mapHeightUi = minimap != null && minimap.sizeDelta.y > 0f
                ? minimap.sizeDelta.y
                : 10.44f;
            var mapWidthUi = mapHeightUi * mapAspect;

            if (minimapPanel != null)
            {
                minimapPanel.sizeDelta = new Vector2(mapWidthUi + frameBorder * 2f, mapHeightUi + frameBorder * 2f);
                EditorUtility.SetDirty(minimapPanel);
                var collider = minimapPanel.GetComponent<BoxCollider2D>();
                if (collider != null)
                {
                    collider.size = new Vector2(mapWidthUi, mapHeightUi);
                    collider.offset = Vector2.zero;
                    EditorUtility.SetDirty(collider);
                }
            }

            if (minimap != null)
            {
                minimap.anchorMin = new Vector2(0.5f, 0.5f);
                minimap.anchorMax = new Vector2(0.5f, 0.5f);
                minimap.pivot = new Vector2(0.5f, 0.5f);
                minimap.sizeDelta = new Vector2(mapWidthUi, mapHeightUi);
                minimap.anchoredPosition = Vector2.zero;
                var image = minimap.GetComponent<RawImage>();
                if (image != null)
                {
                    var color = image.color;
                    color.a = 1f;
                    image.color = color;
                    image.raycastTarget = true;
                    EditorUtility.SetDirty(image);
                }
                EditorUtility.SetDirty(minimap);
            }

            if (crosshairs != null && minimap != null)
            {
                crosshairs.SetParent(minimap, false);
                crosshairs.anchorMin = new Vector2(0.5f, 0.5f);
                crosshairs.anchorMax = new Vector2(0.5f, 0.5f);
                crosshairs.pivot = new Vector2(0.5f, 0.5f);
                crosshairs.sizeDelta = new Vector2(Mathf.Max(0.8f, mapWidthUi * 0.08f), Mathf.Max(0.8f, mapHeightUi * 0.08f));
                crosshairs.anchoredPosition = Vector2.zero;
                EditorUtility.SetDirty(crosshairs);
            }
        }

        static T EnsureComponent<T>(GameObject go) where T : Component
        {
            return go.GetComponent<T>() ?? go.AddComponent<T>();
        }

        static List<GameObject> FindSceneGameObjects(Scene scene, string name)
        {
            var matches = new List<GameObject>();
            foreach (var root in scene.GetRootGameObjects())
            {
                FindNamedObjects(root.transform, name, matches);
            }

            return matches;
        }

        static void FindNamedObjects(Transform transform, string name, ICollection<GameObject> matches)
        {
            if (string.Equals(transform.name, name, StringComparison.OrdinalIgnoreCase))
            {
                matches.Add(transform.gameObject);
            }

            foreach (Transform child in transform)
            {
                FindNamedObjects(child, name, matches);
            }
        }

        static Dictionary<string, TileBase> LoadTileAssets()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Grass"] = "Assets/PalletTiles/grass.asset",
                ["Water"] = "Assets/PalletTiles/water_tile.asset",
                ["Forest"] = "Assets/PalletTiles/forest_tile.asset",
                ["Mountain"] = "Assets/PalletTiles/mountain_tile.asset",
                ["Hill"] = "Assets/PalletTiles/hill_tile.asset",
                ["Road"] = "Assets/PalletTiles/road_tile.asset",
                ["Bridge"] = "Assets/PalletTiles/bridge_tile.asset",
                ["Marsh"] = "Assets/PalletTiles/marsh.asset",
                ["SnowPeak"] = "Assets/PalletTiles/mountain_snow_tile.asset",
                ["Volcano"] = "Assets/PalletTiles/mountain_volcano_tile.asset",
                ["Library"] = "Assets/PalletTiles/library_tile.asset",
                ["Ruins"] = "Assets/PalletTiles/ruins_tile.asset",
                ["Sage"] = "Assets/PalletTiles/sage_tile.asset",
                ["Temple"] = "Assets/PalletTiles/temple_tile.asset",
                ["Tomb"] = "Assets/PalletTiles/tomb_tile.asset",
                ["Tower"] = "Assets/PalletTiles/tower/neutral_tower.asset",
                ["Castle"] = "Assets/PalletTiles/city/neutral_castle_city_tile.asset",
                ["NeutralCastle"] = "Assets/PalletTiles/city/neutral_castle_city_tile.asset"
            };

            foreach (var clan in new[] { "Sirians", "StormGiants", "GreyDwarves", "OrcsOfKor", "Elvallie", "Selentines", "HorseLords", "LordBane" })
            {
                map[clan + "Castle"] = "Assets/PalletTiles/city/" + clan.ToLowerInvariant() + "_castle_city_tile.asset";
            }

            var assets = new Dictionary<string, TileBase>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in map)
            {
                var tile = AssetDatabase.LoadAssetAtPath<TileBase>(pair.Value);
                if (tile != null)
                {
                    assets[pair.Key] = tile;
                }
            }

            if (!assets.ContainsKey("Grass"))
            {
                throw new InvalidOperationException("Could not load grass tile asset.");
            }

            return assets;
        }

        static TileBase FindCityTile(IDictionary<string, TileBase> tileAssets, string clan)
        {
            if (!string.IsNullOrWhiteSpace(clan) && tileAssets.TryGetValue(clan + "Castle", out var tile))
            {
                return tile;
            }

            return tileAssets.TryGetValue("NeutralCastle", out var neutral)
                ? neutral
                : tileAssets["Grass"];
        }

        static GameObject FindOrCreateRoot(Scene scene, string name)
        {
            var existing = scene.GetRootGameObjects()
                .FirstOrDefault(go => string.Equals(go.name, name, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
            {
                return existing;
            }

            var created = new GameObject(name);
            SceneManager.MoveGameObjectToScene(created, scene);
            return created;
        }

        static GameObject FindRoot(Scene scene, string name)
        {
            return scene.GetRootGameObjects()
                .FirstOrDefault(go => string.Equals(go.name, name, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"Could not find root GameObject '{name}' in scene '{scene.path}'.");
        }

        static IEnumerable<T> GetDirectChildComponents<T>(GameObject container) where T : Component
        {
            foreach (Transform child in container.transform)
            {
                var component = child.GetComponent<T>();
                if (component != null)
                {
                    yield return component;
                }
            }
        }

        static void ConfigureGeneratedContainers(Scene scene, int cityCount, int locationCount)
        {
            var cityContainer = FindOrCreateRoot(scene, "Cities");
            var citySettings = cityContainer.GetComponent<CityContainer>();
            if (citySettings != null)
            {
                citySettings.ImportCitesFromTilemap = false;
                citySettings.Reset = false;
                citySettings.TotalCities = cityCount;
            }

            var locationContainer = FindOrCreateRoot(scene, "Locations");
            var locationSettings = locationContainer.GetComponent<LocationContainer>();
            if (locationSettings != null)
            {
                locationSettings.ImportLocationsFromTilemap = false;
                locationSettings.Reset = false;
                locationSettings.TotalLocations = locationCount;
            }
        }

        static void ClearEditorTileCaches()
        {
            CityTile.ClearCityCache();
            LocationTile.ClearLocationCache();
        }

        static void ClearChildren(GameObject container)
        {
            for (var index = container.transform.childCount - 1; index >= 0; index--)
            {
                UnityEngine.Object.DestroyImmediate(container.transform.GetChild(index).gameObject);
            }
        }

        static IReadOnlyList<JObject> LoadMapTiles(string path)
        {
            var token = JToken.Parse(File.ReadAllText(path));
            return (token.Type == JTokenType.Array ? (JArray)token : token["Tiles"] as JArray)
                ?.OfType<JObject>()
                .ToArray()
                ?? throw new InvalidDataException("Map.json must contain a Tiles array.");
        }

        static IReadOnlyList<JObject> LoadRecords(string path)
        {
            return JArray.Parse(File.ReadAllText(path))
                .OfType<JObject>()
                .ToArray();
        }

        static IReadOnlyList<JObject> GetUnityVisibleLocations(IReadOnlyList<JObject> locations)
        {
            return locations
                .Where(IsUnityVisibleLocation)
                .ToArray();
        }

        static bool IsUnityVisibleLocation(JObject location)
        {
            return location.Value<bool?>("RenderInUnity") != false;
        }

        static IReadOnlyList<JObject> LoadOptionalRecords(string path)
        {
            return File.Exists(path)
                ? LoadRecords(path)
                : Array.Empty<JObject>();
        }

        static void WriteJson(string path, JObject json)
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(path, json.ToString(), Encoding.UTF8);
        }

        static IEnumerable<GameObject> Flatten(GameObject root)
        {
            yield return root;
            foreach (Transform child in root.transform)
            {
                foreach (var item in Flatten(child.gameObject))
                {
                    yield return item;
                }
            }
        }

        static void EnsureBuildSettings(string scenePath)
        {
            var existing = EditorBuildSettings.scenes
                .Select(scene => scene.path)
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .ToList();
            if (!existing.Contains(scenePath, StringComparer.OrdinalIgnoreCase))
            {
                existing.Add(scenePath);
            }

            EditorBuildSettings.scenes = existing
                .Select(path => new EditorBuildSettingsScene(path, true))
                .ToArray();
        }

        static void AddSceneCheck(bool passed, JArray checks, JArray issues, string check, string issue)
        {
            if (passed)
            {
                checks.Add(check);
            }
            else
            {
                issues.Add(issue);
            }
        }

        static string ReadArg(string[] args, string name, string fallback)
        {
            var prefix = name + "=";
            var value = args.FirstOrDefault(arg => arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            return string.IsNullOrWhiteSpace(value) ? fallback : value.Substring(prefix.Length);
        }

        static int ReadIntArg(string[] args, string name, int fallback)
        {
            var value = ReadArg(args, name, string.Empty);
            return int.TryParse(value, out var parsed) ? parsed : fallback;
        }
    }
}
