using System;
using System.Collections.Generic;
using Wism.Client.Core;
using Wism.Client.Data.Entities;

namespace Wism.Client.Data
{
    internal static class CampaignValidation
    {
        public static void Check(GameEntity game)
        {
            var world = game.World;
            if (world?.Tiles == null || world.MapXUpperBound <= 0 || world.MapYUpperBound <= 0 ||
                (long)world.MapXUpperBound * world.MapYUpperBound != world.Tiles.Length)
                throw Invalid("map dimensions");
            if (game.Players == null || game.CurrentPlayerIndex < 0 ||
                game.CurrentPlayerIndex >= game.Players.Length || !Enum.IsDefined(typeof(GameState), game.GameState) ||
                game.Random == null || game.LastArmyId < 0 || game.LastArmyId == int.MaxValue)
                throw Invalid("campaign state");

            if (game.Random.SeedArray != null &&
                (game.Random.SeedArray.Length != 56 || game.Random.Inext < 0 || game.Random.Inext >= 56 ||
                 game.Random.Inextp < 0 || game.Random.Inextp >= 56))
                throw Invalid("random state");

            bool OnMap(int x, int y) => x >= 0 && y >= 0 && x < world.MapXUpperBound && y < world.MapYUpperBound;
            var clans = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var armies = new HashSet<int>();
            foreach (var player in game.Players)
            {
                if (string.IsNullOrWhiteSpace(player?.ClanShortName) || !clans.Add(player.ClanShortName) ||
                    player.Turn < 0 || player.Turn == int.MaxValue)
                    throw Invalid("player or turn");
                foreach (var army in player.Armies ?? Array.Empty<ArmyEntity>())
                    if (army == null || !OnMap(army.X, army.Y) || army.Id <= 0 || army.Id > game.LastArmyId ||
                        !armies.Add(army.Id) || string.IsNullOrWhiteSpace(army.ArmyShortName))
                        throw Invalid("army identity or position");
            }
            // Neutral guards have no player roster. Their sole persisted identity is on the city tile.
            foreach (var city in world.Cities ?? Array.Empty<CityEntity>())
            {
                if (city == null || !OnMap(city.X, city.Y)) throw Invalid("city position");
                if (string.Equals(game.ModKitSelection?.ModRootId, "warlords-classic", StringComparison.OrdinalIgnoreCase) &&
                    (city.Defense < 0 || city.Defense > Wism.Client.MapObjects.City.MaxDefense))
                    throw Invalid("city defense tier");
                if (clans.Contains(city.ClanShortName)) continue;
                var guard = world.Tiles[city.X + city.Y * world.MapXUpperBound]?.ArmyIds;
                if (guard != null && guard.Length > 0 &&
                    (guard.Length != 1 || guard[0] <= 0 || guard[0] > game.LastArmyId || !armies.Add(guard[0])))
                    throw Invalid("neutral garrison");
            }
            var placed = new HashSet<int>();
            void CheckOccupants(int[] ids, HashSet<int> seen)
            {
                foreach (var id in ids ?? Array.Empty<int>())
                    if (!armies.Contains(id) || !seen.Add(id)) throw Invalid("tile occupants");
            }

            for (int i = 0; i < world.Tiles.Length; ++i)
            {
                var tile = world.Tiles[i];
                if (tile == null || tile.X != i % world.MapXUpperBound || tile.Y != i / world.MapXUpperBound ||
                    string.IsNullOrWhiteSpace(tile.TerrainShortName))
                    throw Invalid("tile coordinates or terrain");
                CheckOccupants(tile.ArmyIds, placed);
                CheckOccupants(tile.VisitingArmyIds, placed);
            }
            foreach (var site in world.Locations ?? Array.Empty<LocationEntity>())
                if (site == null || !OnMap(site.X, site.Y)) throw Invalid("site position");
        }

        private static SaveCompatibilityException Invalid(string field) =>
            new SaveCompatibilityException($"Invalid {field} in saved campaign. Try another save or the previous autosave.");
    }
}
