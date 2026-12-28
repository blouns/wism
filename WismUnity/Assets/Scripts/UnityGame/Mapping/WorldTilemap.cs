using Assets.Scripts.Common;
using Assets.Scripts.Managers;
using Assets.Scripts.UI;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Tilemaps;
using Wism.Client.Core;
using Wism.Client.Modules;
using Wism.Client.Modules.Profiles;
using Terrain = Wism.Client.MapObjects.Terrain;
using Tile = Wism.Client.Core.Tile;

namespace Assets.Scripts.Tilemaps
{
    public class WorldTilemap : MonoBehaviour
    {
        private Tilemap tileMap;
        private GameObject searchGO;
        private Sprite searchSpriteBeforeDeath;

        public void Start()
        {
            this.tileMap = this.transform.GetComponent<Tilemap>();
        }

        public World CreateWorldFromScene()
        {
            var unityManagerGO = UnityUtilities.GameObjectHardFind("UnityManager");
            var debugManager = unityManagerGO.GetComponent<DebugManager>();
            var gameManager = unityManagerGO.GetComponent<GameManager>();

            MapBuilder.Initialize(gameManager.ModPath, gameManager.WorldName);
            debugManager.LogInformation("Initialized MapBuilder");

            Tile[,] gameMap;
            if (ShouldBuildFromMapJson(gameManager.ModPath, gameManager.WorldName))
            {
                gameMap = CreateGameMapFromMapJson(gameManager.ModPath, gameManager.WorldName, out var repainted);
                debugManager.LogInformation($"Loaded map from {WorldMapJson.FileName}; repainted {repainted} scene cells");
            }
            else
            {
                gameMap = CreateGameMapFromTiles();
                debugManager.LogInformation("Loaded map from Unity Tiles");
            }

            MapBuilder.AffixMapObjects(gameMap);

            debugManager.LogInformation("Affixed map objects");
            World.CreateWorld(gameMap);
            debugManager.LogInformation("Created world from game map");
            World.Current.Name = gameManager.WorldName;

            return World.Current;
        }

        /// <summary>
        /// Builds the game map from the world's Map.json when the active mod root is a named root
        /// (it has modroot.json, as imported roots do). Bundled content keeps using the scene tiles.
        /// </summary>
        internal static bool ShouldBuildFromMapJson(string modPath, string worldName)
        {
            return !string.IsNullOrWhiteSpace(ModRootManifest.ReadId(modPath)) &&
                   WorldMapJson.Exists(modPath, worldName);
        }

        private Tile[,] CreateGameMapFromTiles()
        {
            TileBase[] tilemapTiles = GetUnityTiles(out int boundsX, out int boundsY);
            Tile[,] gameMap = new Tile[boundsX, boundsY];

            for (int y = 0; y < boundsY; y++)
            {
                for (int x = 0; x < boundsX; x++)
                {
                    TileBase unityTile = tilemapTiles[x + y * boundsX];
                    Tile gameTile = new Tile();
                    gameMap[x, y] = gameTile;

                    if (unityTile != null)
                    {
                        gameTile.Terrain = ClassifyTile(unityTile);
                        if (gameTile.Terrain == null)
                        {
                            throw new InvalidOperationException("Failed to create world; unknown terrain type: " + unityTile.name);
                        }
                    }
                    else
                    {
                        // Null or empty tiles are "Void"
                        gameTile.Terrain = MapBuilder.TerrainKinds["Void"];
                    }
                }
            }

            return gameMap;
        }

        /// <summary>
        /// Classic draws terrain and sites from the selected world before CityManager applies ownership.
        /// Other named roots without sheet art can reuse matching tiles from the scene.
        /// </summary>
        internal void PaintSavedWorld(string modPath, string worldName)
        {
            // Repaint only. The load command restores occupants, boons and RNG.
            if (ShouldBuildFromMapJson(modPath, worldName))
                CreateGameMapFromMapJson(modPath, worldName, out _);
        }

        private Tile[,] CreateGameMapFromMapJson(string modPath, string worldName, out int repainted)
        {
            var entity = WorldMapJson.Read(modPath, worldName);
            var gameMap = WorldMapJson.BuildTerrainGrid(entity, MapBuilder.TerrainKinds, WorldMapJson.MapPath(modPath, worldName));
            var width = gameMap.GetLength(0);
            var height = gameMap.GetLength(1);

            var tilemap = GetComponent<Tilemap>();
            var sceneTiles = GetUnityTiles(out int boundsX, out int boundsY);
            var palette = BuildTerrainPalette(sceneTiles);
            UnityGame.ModKit.UnityPresentationSprites.EnsureLoaded();
            var words = new string[width, height];
            foreach (var entry in entity.Tiles) words[entry.X, entry.Y] = entry.SourceRawWord;
            var origin = tilemap.cellBounds.min;
            var sameSize = boundsX == width && boundsY == height;
            if (!sameSize)
            {
                tilemap.ClearAllTiles();
            }

            // The installed Classic sheets cover every cell. Other packs can still reuse scene overlays.
            var classic = UnityGame.ModKit.ClassicArtwork.Active;
            var sites = new Dictionary<Vector2Int, string>();
            if (classic)
            {
                var folder = System.IO.Path.Combine(modPath, ModFactory.WorldsPath, worldName);
                foreach (var site in ModFactory.LoadLocationInfos(folder))
                    sites.Add(new Vector2Int(site.X, site.Y), site.Terrain);
            }
            var usedTerrain = new HashSet<string>(gameMap.Cast<Tile>().Select(tile => tile.Terrain.ShortName));

            repainted = 0;
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    var terrain = gameMap[x, y].Terrain;
                    var cell = new Vector3Int(origin.x + x, origin.y + y, 0);
                    int road = words[x, y] == "0x8117" && terrain.ShortName == "Road"
                        ? UnityGame.ModKit.ClassicArtwork.RoadVariant(gameMap, x, y) : -1;
                    var art = sites.TryGetValue(new Vector2Int(x, y), out var siteTerrain)
                        ? UnityGame.ModKit.ClassicArtwork.Site(words[x, y], siteTerrain)
                        : UnityGame.ModKit.ClassicArtwork.Terrain(words[x, y], terrain.ShortName, road);
                    if (sameSize && !classic)
                    {
                        var sceneTile = sceneTiles[x + y * boundsX];
                        var sceneTerrain = sceneTile == null ? MapBuilder.TerrainKinds["Void"] : ClassifyTile(sceneTile);
                        if (sceneTerrain != null &&
                            ((art == null && sceneTerrain.ShortName == terrain.ShortName) || !usedTerrain.Contains(sceneTerrain.ShortName)))
                        {
                            continue;
                        }
                    }

                    if (terrain.ShortName == WorldMapJson.VoidTerrainShortName)
                    {
                        tilemap.SetTile(cell, null);
                    }
                    else if (art != null)
                    {
                        tilemap.SetTile(cell, art);
                    }
                    else if (palette.TryGetValue(terrain.ShortName, out var paint))
                    {
                        tilemap.SetTile(cell, paint);
                    }
                    else
                    {
                        throw new InvalidOperationException(
                            $"Failed to create world; the scene has no tile to draw terrain '{terrain.ShortName}' at ({x},{y}).");
                    }

                    repainted++;
                }
            }

            if (!sameSize)
            {
                tilemap.CompressBounds();
            }

            if (classic) tilemap.RefreshAllTiles();
            return gameMap;
        }

        /// <summary>One scene tile per terrain, chosen by name so the choice is stable between runs.</summary>
        private static Dictionary<string, TileBase> BuildTerrainPalette(TileBase[] sceneTiles)
        {
            var palette = new Dictionary<string, TileBase>();
            foreach (var tile in sceneTiles.Where(t => t != null).Distinct().OrderBy(t => t.name, StringComparer.Ordinal))
            {
                var terrain = ClassifyTile(tile);
                if (terrain != null && !palette.ContainsKey(terrain.ShortName))
                {
                    palette[terrain.ShortName] = tile;
                }
            }

            return palette;
        }

        private static Terrain ClassifyTile(TileBase unityTile)
        {
            var name = unityTile.name.ToLowerInvariant();
            foreach (Terrain terrain in MapBuilder.TerrainKinds.Values)
            {
                if (name.Contains(terrain.ShortName.ToLowerInvariant()))
                {
                    return terrain;
                }
            }

            return null;
        }

        internal List<(int, int)> GetLocationsWithCityTerrain()
        {
            var tilemapTiles = GetUnityTiles(out int boundsX, out int boundsY);
            var tiles = new List<(int, int)>();
            for (int y = 0; y < boundsY; y++)
            {
                for (int x = 0; x < boundsX; x++)
                {
                    var unityTile = tilemapTiles[x + y * boundsX];

                    if (unityTile != null &&
                        unityTile.name.ToLowerInvariant().Contains("castle"))
                    {
                        tiles.Add((x, y));
                    }
                }
            }

            return tiles;
        }

        public void ShowSearchIcon(int x, int y)
        {
            this.searchGO = UnityUtilities.GameObjectHardFind("Search");
            this.searchGO.transform.position = ConvertGameToUnityVector(x, y);
            this.searchGO.SetActive(true);
        }

        public void HideSearchIcon()
        {
            if (this.searchGO)
            {
                this.searchGO.SetActive(false);
                if (this.searchSpriteBeforeDeath != null && this.searchGO.TryGetComponent<SpriteRenderer>(out var renderer))
                {
                    renderer.sprite = this.searchSpriteBeforeDeath;
                    this.searchSpriteBeforeDeath = null;
                }
            }
        }

        internal void ShowSearchDeathIcon(Sprite sprite)
        {
            if (sprite != null && this.searchGO != null && this.searchGO.TryGetComponent<SpriteRenderer>(out var renderer))
            {
                this.searchSpriteBeforeDeath = renderer.sprite;
                renderer.sprite = sprite;
            }
        }

        internal Tilemap GetTilemap()
        {
            return this.tileMap;
        }

        internal void RefreshTile(Vector3 position)
        {
            this.tileMap.RefreshTile(this.tileMap.WorldToCell(position));
        }

        internal void SetTile(Vector3 position, TileBase tile)
        {
            this.tileMap.SetTile(this.tileMap.WorldToCell(position), tile);
        }

        public Vector3 ConvertGameToUnityVector(int gameX, int gameY)
        {
            return MapUtilities.ConvertGameToUnityVector(gameX, gameY, this);
        }

        public Vector2Int ConvertUnityToGameVector(Vector3 worldVector)
        {
            return MapUtilities.ConvertUnityToGameVector(worldVector, this);
        }

        private TileBase[] GetUnityTiles(out int xSize, out int ySize)
        {
            // Constrain bounds
            const int maxSize = 1000;
            Tilemap tilemap = GetComponent<Tilemap>();

            tilemap.CompressBounds();
            xSize = Mathf.Min(tilemap.size.x, maxSize);
            ySize = Mathf.Min(tilemap.size.y, maxSize);
            tilemap.size = new Vector3Int(xSize, ySize, 1);
            tilemap.ResizeBounds();

            return tilemap.GetTilesBlock(tilemap.cellBounds);
        }

        public Tile GetClickedTile(Camera followCamera)
        {
            return GetTileAtScreenPosition(followCamera, WismUiInputAdapter.PointerPosition);
        }

        public Tile GetTileAtScreenPosition(Camera followCamera, Vector3 screenPosition)
        {
            if (followCamera == null || World.Current?.Map == null ||
                !followCamera.pixelRect.Contains(new Vector2(screenPosition.x, screenPosition.y)))
            {
                return null;
            }

            Vector3 worldPoint = followCamera.ScreenToWorldPoint(screenPosition);
            var gameCoord = ConvertUnityToGameVector(worldPoint);
            if (gameCoord.x < 0 ||
                gameCoord.y < 0 ||
                gameCoord.x > World.Current.Map.GetUpperBound(0) ||
                gameCoord.y > World.Current.Map.GetUpperBound(1))
            {
                return null;
            }

            return World.Current.Map[gameCoord.x, gameCoord.y];
        }
    }
}
