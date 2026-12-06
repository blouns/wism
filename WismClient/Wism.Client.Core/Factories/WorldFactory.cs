using System.Collections.Generic;
using Wism.Client.Core;
using Wism.Client.Data.Entities;
using Wism.Client.MapObjects;
using Wism.Client.Modules;

namespace Wism.Client.Factories
{
    public static class WorldFactory
    {
        public static World Load(WorldEntity snapshot,
            out Dictionary<int, Tile> armiesNameTileDict,
            out Dictionary<int, Tile> visitingNameTileDict)
        {
            // Load Tiles            
            var xMax = snapshot.MapXUpperBound;
            var yMax = snapshot.MapYUpperBound;
            var map = new Tile[xMax, yMax];

            armiesNameTileDict = new Dictionary<int, Tile>();
            visitingNameTileDict = new Dictionary<int, Tile>();

            for (var y = 0; y < yMax; y++)
            {
                for (var x = 0; x < xMax; x++)
                {
                    var tileEntity = snapshot.Tiles[x + y * xMax];

                    // Tile details
                    var tile = new Tile();
                    tile.X = tileEntity.X;
                    tile.Y = tileEntity.Y;
                    tile.Terrain = MapBuilder.TerrainKinds[tileEntity.TerrainShortName];
                    tile.TowerOwnerClanShortName = tileEntity.TowerOwnerClanShortName;
                    tile.IsTowerRazed = tileEntity.IsTowerRazed;

                    // Items
                    if (tileEntity.Items != null)
                    {
                        tile.Items = new List<Artifact>();
                        foreach (var artifact in tileEntity.Items)
                        {
                            tile.Items.Add(ArtifactFactory.Load(artifact, tile));
                        }
                    }

                    // Locations (circular reference; added to Tile during Location creation)

                    // City no-op (circular reference; added to Tile during City creation)                    

                    // Armies (circular reference; add after army creation)
                    if (tileEntity.ArmyIds != null)
                    {
                        foreach (var armyId in tileEntity.ArmyIds)
                        {
                            if (!armiesNameTileDict.ContainsKey(armyId))
                            {
                                armiesNameTileDict.Add(armyId, tile);
                            }
                        }
                    }

                    // Visiting Armies (circular reference; add after army creation)
                    if (tileEntity.VisitingArmyIds != null)
                    {
                        foreach (var armyId in tileEntity.VisitingArmyIds)
                        {
                            if (!visitingNameTileDict.ContainsKey(armyId))
                            {
                                visitingNameTileDict.Add(armyId, tile);
                            }
                        }
                    }

                    map[x, y] = tile;
                }
            }

            World.CreateWorld(map);
            var world = World.Current;
            world.Name = snapshot.Name;

            foreach (var tile in map)
            {
                if (tile.Items == null) continue;
                foreach (var item in tile.Items)
                    world.AddLooseItem(item, tile);
            }

            // Load late-bound Locations (after world creation) 
            if (snapshot.Locations != null)
            {
                LocationBuilder builder = null;
                foreach (var locationEntity in snapshot.Locations)
                {
                    builder = builder ?? LocationFactory.CreateBuilder(world);
                    var location = LocationFactory.Load(locationEntity, world, builder);
                }
            }

            return world;
        }

        public static World Create(WorldEntity worldEntity)
        {
            // Initalize mod objects
            // TODO: Add Mod Path to WorldEntity to avoid sublte bugs
            MapBuilder.Initialize(ModFactory.ModPath, worldEntity.Name);

            // Create Tiles            
            var xMax = worldEntity.MapXUpperBound;
            var yMax = worldEntity.MapYUpperBound;
            var map = new Tile[xMax, yMax];

            for (var y = 0; y < yMax; y++)
            {
                for (var x = 0; x < xMax; x++)
                {
                    var tileEntity = worldEntity.Tiles[x + y * xMax];

                    // Tile details
                    var tile = new Tile();
                    tile.X = tileEntity.X;
                    tile.Y = tileEntity.Y;
                    tile.Terrain = MapBuilder.TerrainKinds[tileEntity.TerrainShortName];

                    map[x, y] = tile;
                }
            }

            World.CreateWorld(map);
            var world = World.Current;
            world.Name = worldEntity.Name;

            // Load late-bound Locations (after world creation) 
            if (worldEntity.Locations != null)
            {
                var locations = new List<Location>();
                LocationBuilder builder = null;

                foreach (var locationEntity in worldEntity.Locations)
                {
                    builder = builder ?? LocationFactory.CreateBuilder(world);
                    locations.Add(
                        LocationFactory.Create(locationEntity, world, builder));
                }

                MapBuilder.AllocateBoons(locations);
            }

            // Load late-bound Cities (after world creation) 
            if (worldEntity.Cities != null)
            {
                foreach (var cityEntity in worldEntity.Cities)
                {
                    _ = CityFactory.Create(cityEntity, world);
                }
            }

            return world;
        }
    }
}
