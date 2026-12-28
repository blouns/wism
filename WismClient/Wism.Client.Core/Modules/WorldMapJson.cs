using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using Wism.Client.Core;
using Wism.Client.Data.Entities;
using Wism.Client.MapObjects;

namespace Wism.Client.Modules
{
    /// <summary>
    /// Reads a world's Map.json and builds the terrain grid from it. Front ends use this when a world
    /// has no hand-authored scene, such as a world written by an importer.
    /// </summary>
    public static class WorldMapJson
    {
        public const string FileName = "Map.json";
        public const string VoidTerrainShortName = "Void";

        public static string MapPath(string modRoot, string worldName)
        {
            return Path.Combine(modRoot ?? string.Empty, ModFactory.WorldsPath ?? "Worlds", worldName ?? string.Empty, FileName);
        }

        public static bool Exists(string modRoot, string worldName)
        {
            return File.Exists(MapPath(modRoot, worldName));
        }

        /// <summary>Reads and checks Map.json. Throws <see cref="InvalidDataException"/> naming the file and the first problem.</summary>
        public static WorldEntity Read(string modRoot, string worldName)
        {
            var path = MapPath(modRoot, worldName);
            if (!File.Exists(path))
            {
                throw new FileNotFoundException($"World map not found: {path}", path);
            }

            WorldEntity entity;
            try
            {
                entity = JsonConvert.DeserializeObject<WorldEntity>(File.ReadAllText(path));
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException($"{path}: {ex.Message}", ex);
            }

            Check(entity, path);
            return entity;
        }

        /// <summary>
        /// Builds a terrain grid indexed [x, y]. Cells the file leaves out are Void. Throws when a tile names
        /// terrain that the mod does not define.
        /// </summary>
        public static Tile[,] BuildTerrainGrid(WorldEntity entity, IReadOnlyDictionary<string, Terrain> terrainKinds, string source = null)
        {
            if (terrainKinds == null)
            {
                throw new ArgumentNullException(nameof(terrainKinds));
            }

            Check(entity, source ?? FileName);
            var width = entity.MapXUpperBound;
            var height = entity.MapYUpperBound;
            var grid = new Tile[width, height];
            foreach (var tileEntity in entity.Tiles)
            {
                if (!terrainKinds.TryGetValue(tileEntity.TerrainShortName ?? string.Empty, out var terrain))
                {
                    throw new InvalidDataException(
                        $"{source ?? FileName}: tile ({tileEntity.X},{tileEntity.Y}) uses unknown terrain '{tileEntity.TerrainShortName}'.");
                }

                grid[tileEntity.X, tileEntity.Y] = new Tile { Terrain = terrain };
            }

            terrainKinds.TryGetValue(VoidTerrainShortName, out var voidTerrain);
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    if (grid[x, y] == null)
                    {
                        if (voidTerrain == null)
                        {
                            throw new InvalidDataException($"{source ?? FileName}: tile ({x},{y}) is missing and the mod has no Void terrain.");
                        }

                        grid[x, y] = new Tile { Terrain = voidTerrain };
                    }
                }
            }

            return grid;
        }

        private static void Check(WorldEntity entity, string path)
        {
            if (entity == null)
            {
                throw new InvalidDataException($"{path}: the file is empty.");
            }

            // MapXUpperBound and MapYUpperBound hold the width and height despite their names.
            if (entity.MapXUpperBound <= 0 || entity.MapYUpperBound <= 0 || entity.MapXUpperBound > 1000 || entity.MapYUpperBound > 1000)
            {
                throw new InvalidDataException($"{path}: map size {entity.MapXUpperBound}x{entity.MapYUpperBound} is out of range (1-1000).");
            }

            if (entity.Tiles == null)
            {
                throw new InvalidDataException($"{path}: the file has no Tiles.");
            }

            var seen = new HashSet<int>();
            foreach (var tile in entity.Tiles)
            {
                if (tile == null || tile.X < 0 || tile.Y < 0 || tile.X >= entity.MapXUpperBound || tile.Y >= entity.MapYUpperBound)
                {
                    throw new InvalidDataException($"{path}: tile ({tile?.X},{tile?.Y}) is outside the {entity.MapXUpperBound}x{entity.MapYUpperBound} map.");
                }

                if (!seen.Add(tile.X + tile.Y * entity.MapXUpperBound))
                {
                    throw new InvalidDataException($"{path}: tile ({tile.X},{tile.Y}) appears more than once.");
                }
            }
        }
    }
}
