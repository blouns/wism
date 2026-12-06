using System;
using System.IO;
using Wism.Client.Core;
using Wism.Client.Data.Entities;
using Wism.Client.MapObjects;
using Wism.Client.Modules;

namespace Wism.Client.Factories
{
    public class LocationFactory
    {
        internal static Location Load(LocationEntity locationEntity, World world)
        {
            return Load(locationEntity, world, null);
        }

        // Pass one builder for all locations of a world load: each builder re-reads the location mod file.
        internal static Location Load(LocationEntity locationEntity, World world, LocationBuilder builder)
        {
            if (locationEntity is null)
            {
                throw new ArgumentNullException(nameof(locationEntity));
            }

            builder = builder ?? CreateBuilder(world);
            builder.AddLocation(world, locationEntity.X, locationEntity.Y, locationEntity.LocationShortName);

            var location = world.Map[locationEntity.X, locationEntity.Y].Location;
            location.Id = locationEntity.Id;
            if (locationEntity.Boon != null)
            {
                location.Boon = BoonFactory.Load(locationEntity.Boon);
            }

            location.Monster = locationEntity.Monster;
            location.Searched = locationEntity.Searched;

            return location;
        }

        internal static Location Create(LocationEntity locationEntity, World world)
        {
            return Create(locationEntity, world, null);
        }

        internal static Location Create(LocationEntity locationEntity, World world, LocationBuilder builder)
        {
            if (locationEntity is null)
            {
                throw new ArgumentNullException(nameof(locationEntity));
            }

            builder = builder ?? CreateBuilder(world);
            builder.AddLocation(world, locationEntity.X, locationEntity.Y, locationEntity.LocationShortName);

            return world.Map[locationEntity.X, locationEntity.Y].Location;
        }

        // Counts builder (location mod file) reads on this thread so tests can guard one read per world load.
        [ThreadStatic]
        internal static int BuildersCreatedOnThread;

        internal static LocationBuilder CreateBuilder(World world)
        {
            BuildersCreatedOnThread++;
            return new LocationBuilder(ResolveLocationModulePath(world.Name));
        }

        private static string ResolveLocationModulePath(string worldName)
        {
            var path = Path.Combine(ModFactory.ModPath, ModFactory.WorldsPath, worldName);
            if (File.Exists(Path.Combine(path, "Location.json")))
            {
                return path;
            }

            var fallback = Path.Combine(ModFactory.ModPath, ModFactory.WorldsPath, ModFactory.WorldPath);
            if (File.Exists(Path.Combine(fallback, "Location.json")))
            {
                return fallback;
            }

            return path;
        }
    }
}
