using Assets.Scripts.Managers;
using Assets.Scripts.Tilemaps;
using System;
using Wism.Client.Data.Entities;

namespace Assets.Scripts.UnityGame.Factories
{
    public class UnityWorldFactory
    {
        private DebugManager debugManager;

        public UnityWorldFactory(DebugManager debugManager)
        {
            this.debugManager = debugManager ?? throw new ArgumentNullException(nameof(debugManager));
        }

        /// <summary>
        /// Creates a WorldEntity from a scene
        /// </summary>
        /// <param name="worldName">World name</param>
        /// <param name="tilemap">WorldTilemap from scene</param>
        /// <returns>WorldEntity from a scene</returns>
        public WorldEntity CreateWorld(string worldName, UnityManager unityManager)
        {
            if (string.IsNullOrWhiteSpace(worldName))
            {
                throw new ArgumentException($"'{nameof(worldName)}' cannot be null or whitespace.", nameof(worldName));
            }

            if (unityManager is null)
            {
                throw new ArgumentNullException(nameof(unityManager));
            }

            WorldEntity entity = new WorldEntity();

            entity.Name = worldName;
            entity.Tiles = CreateTiles(unityManager.WorldTilemap, out int mapWidth, out int mapHeight);
            entity.MapXUpperBound = mapWidth;
            entity.MapYUpperBound = mapHeight;

            if (WorldTilemap.ShouldBuildFromMapJson(Wism.Client.Modules.ModFactory.ModPath, worldName))
            {
                var folder = System.IO.Path.Combine(Wism.Client.Modules.ModFactory.ModPath,
                    Wism.Client.Modules.ModFactory.WorldsPath, worldName);
                var cities = new System.Collections.Generic.List<CityEntity>();
                foreach (var city in Wism.Client.Modules.ModFactory.LoadCityInfos(folder))
                    cities.Add(new CityEntity { CityShortName = city.ShortName, ClanShortName = city.ClanName,
                        Defense = city.Defense, X = city.X, Y = city.Y });
                entity.Cities = cities.ToArray();
                var sites = new System.Collections.Generic.List<LocationEntity>();
                foreach (Wism.Client.Modules.Infos.LocationInfo site in Wism.Client.Modules.ModFactory.LoadLocationInfos(folder))
                    sites.Add(new LocationEntity { LocationShortName = site.ShortName, X = site.X, Y = site.Y });
                entity.Locations = sites.ToArray();
                return entity;
            }

            var cityFactory = new UnityCityFactory(this.debugManager);
            entity.Cities = cityFactory.CreateCities(worldName, unityManager);

            var locationFactory = new UnityLocationFactory(this.debugManager);
            entity.Locations = locationFactory.CreateLocations(worldName, unityManager);

            return entity;
        }

        private TileEntity[] CreateTiles(WorldTilemap tilemap, out int mapWidth, out int mapHeight)
        {
            var map = tilemap.CreateWorldFromScene().Map;
            var xUpperBound = map.GetUpperBound(0);
            var yUpperBound = map.GetUpperBound(1);

            mapWidth = xUpperBound + 1;
            mapHeight = yUpperBound + 1;

            // Flatten 2D-array. WorldEntity uses size/count fields despite the legacy "UpperBound" names.
            TileEntity[] tiles = new TileEntity[mapWidth * mapHeight];
            for (int y = 0; y <= yUpperBound; y++)
            {
                for (int x = 0; x <= xUpperBound; x++)
                {
                    var tile = map[x, y];
                    tiles[x + y * mapWidth] = new TileEntity()
                    {
                        // Only set terrain and location; other details added later
                        TerrainShortName = tile.Terrain.ShortName,
                        X = tile.X,
                        Y = tile.Y
                    };
                }
            }

            return tiles;
        }
    }
}
