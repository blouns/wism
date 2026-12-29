using System;
using System.Collections.Generic;
using System.Linq;
using Wism.Client.Core;
using Wism.Client.MapObjects;

namespace Wism.Client.AI.Services
{
    public class CityTargetEvaluator
    {
        private const int OpeningExpansionCityCount = 4;
        private const double OpeningNeutralExpansionBonus = 4.0;

        public City SelectTarget(List<Army> armies, List<City> cities)
        {
            if (armies == null || armies.Count == 0 || cities == null || cities.Count == 0)
            {
                return null;
            }

            return cities
                .Where(city => city != null && city.Tile != null && city.Clan != armies[0].Clan)
                .Select(city => new
                {
                    City = city,
                    Score = Score(armies, city),
                    Distance = GetDistanceToCity(armies[0].Tile, city)
                })
                .OrderByDescending(candidate => candidate.Score)
                .ThenBy(candidate => candidate.Distance)
                .ThenBy(candidate => candidate.City.ShortName)
                .Select(candidate => candidate.City)
                .FirstOrDefault();
        }

        public double Score(List<Army> armies, City city) => Score(armies, city, out _);

        internal double Score(List<Army> armies, City city, out int distance)
        {
            distance = int.MaxValue;
            if (armies == null || armies.Count == 0 || city == null || city.Tile == null)
            {
                return 0.0;
            }

            distance = GetDistanceToCity(armies[0].Tile, city);
            var value = 1.0 + (city.Income / 20.0) + (city.Defense / 20.0);
            var owner = city.Clan?.Player;

            if (city.Clan == null || city.Clan.ShortName == "Neutral")
            {
                value += 1.25;
                if (IsOpeningExpansion(armies[0].Player))
                {
                    value += OpeningNeutralExpansionBonus;
                }
            }
            else
            {
                value += 2.0;
            }

            if (owner != null)
            {
                if (owner.CityCount == 1)
                {
                    value += 12.0;
                }

                if (owner.Capitol == city)
                {
                    value += 1.5;
                }
            }

            if (!HasOtherClanArmy(city, armies[0].Clan))
            {
                value += 2.0;
            }

            if (CanCaptureDirectly(armies, city))
            {
                value += 4.0;
            }

            return value / (distance + 1);
        }

        // Same answer and dead-army pruning as MusterArmies().Any(...), without the per-call list.
        private static bool HasOtherClanArmy(City city, Clan clan)
        {
            var tiles = city.GetTiles();
            var found = false;
            for (var i = 0; i < 4; i++)
            {
                if (!tiles[i].HasArmies() || found)
                {
                    continue;
                }

                var tileArmies = tiles[i].Armies;
                for (var j = 0; j < tileArmies.Count; j++)
                {
                    if (tileArmies[j].Clan != clan)
                    {
                        found = true;
                        break;
                    }
                }
            }

            return found;
        }

        private static bool IsOpeningExpansion(Player player)
        {
            return player != null && player.CityCount < OpeningExpansionCityCount;
        }

        public int GetDistanceToCity(Tile origin, City city)
        {
            if (origin == null || city == null)
            {
                return int.MaxValue;
            }

            var best = int.MaxValue;
            foreach (var tile in city.GetTiles())
            {
                if (tile == null)
                {
                    continue;
                }

                var distance = Math.Abs(origin.X - tile.X) + Math.Abs(origin.Y - tile.Y);
                if (distance < best)
                {
                    best = distance;
                }
            }

            return best;
        }

        private static bool CanCaptureDirectly(List<Army> armies, City city)
        {
            var player = armies[0].Player;
            var origin = armies[0].Tile;
            if (player == null || origin == null || city.Clan == player.Clan)
            {
                return false;
            }

            return city.GetTiles().Any(tile =>
                tile != null &&
                origin.IsNeighbor(tile) &&
                tile.HasRoom(1) &&
                !tile.MusterArmy().Any(army => army.Clan != player.Clan) &&
                armies.Any(army =>
                    !army.IsDead &&
                    army.Player == player &&
                    army.Tile == origin &&
                    army.MovesRemaining >= tile.Terrain.MovementCost));
        }
    }
}
