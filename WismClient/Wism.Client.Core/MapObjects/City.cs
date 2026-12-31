using System;
using System.Collections.Generic;
using System.Linq;
using Wism.Client.Core;
using Wism.Client.Core.Armies;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;

namespace Wism.Client.MapObjects
{
    public class City : MapObject, IBuildable
    {
        public const int MaxDefense = 9;

        private CityInfo info;

        private City(CityInfo info)
        {
            this.info = info ?? throw new ArgumentNullException(nameof(info));
            this.Defense = info.Defense;
            this.DisplayName = info.DisplayName;
            this.Barracks = new Barracks(this, info.ProductionInfos);
        }

        public int Defense { get; set; }

        // A fortification tier is distinct from the per-defender combat modifier.
        private static readonly int[] ClassicDefenseBonuses = { 0, 0, 1, 1, 1, 1, 1, 2, 2, 3 };

        public int GetCombatDefenseBonus() => CombatDefenseBonus;

        internal int CombatDefenseBonus
        {
            get
            {
                if (Clan.ShortName == "Neutral") return 0; // The generated guard already uses the tier.
                if (!Game.Current.IsImportedClassic) return Defense;
                if (Defense < 0 || Defense > MaxDefense) throw new InvalidOperationException("Invalid city defense tier.");
                return ClassicDefenseBonuses[Defense];
            }
        }

        internal void CaptureAfterBattle(Player winner)
        {
            bool damage = Game.Current.IsImportedClassic && Clan != winner.Clan && Clan.ShortName != "Neutral";
            winner.ClaimCity(this);
            if (damage && Defense > 0) Defense--;
        }

        public Clan Clan { get; private set; }

        public int Income => this.Info.Income;

        public override string ShortName => this.Info.ShortName;

        public Barracks Barracks { get; set; }

        public CityInfo Info
        {
            get
            {
                if (this.info == null)
                {
                    this.info = MapBuilder.FindCityInfo(this.ShortName);
                }

                return this.info;
            }
        }

        public bool TryBuild()
        {
            if (this.Defense == MaxDefense)
            {
                return false;
            }

            var cost = this.GetCostToBuild();
            if (this.Player.Gold >= cost)
            {
                this.Player.Gold -= cost;
                this.Defense++;
                return true;
            }

            return false;
        }

        /// <summary>
        ///     Reduces the city to ruins! This is irreparable and causes a reputation hit.
        /// </summary>
        public void Raze()
        {
            this.RerouteIncomingProduction(this.Player);

            var tiles = this.GetTiles();
            for (var i = 0; i < 4; i++)
            {
                tiles[i].RazeInternal();
            }

            // Reset production
            this.Barracks.Reset();
        }

        public static City Create(CityInfo info)
        {
            return new City(info);
        }

        public City Clone()
        {
            return Create(this.Info);
        }

        public List<Army> MusterArmies()
        {
            var armies = new List<Army>();

            var tiles = this.GetTiles();
            for (var i = 0; i < 4; i++)
            {
                if (tiles[i].HasArmies())
                {
                    armies.AddRange(tiles[i].Armies);
                }
            }

            return armies;
        }

        /// <summary>
        ///     Gets the tiles for the city (2x2)
        /// </summary>
        /// <returns>Array contain four tiles</returns>
        public Tile[] GetTiles()
        {
            if (this.Tile == null)
            {
                throw new InvalidOperationException("Cannot get tiles as the Tile was null.");
            }

            // Same cells and out-of-bounds nulls as GetNineGrid [1,0],[1,1],[2,0],[2,1], without the 3x3 allocation.
            var map = World.Current.Map;
            var x = this.Tile.X;
            var y = this.Tile.Y;
            return new Tile[4]
            {
                GetMapTileOrNull(map, x, y - 1),
                GetMapTileOrNull(map, x, y),
                GetMapTileOrNull(map, x + 1, y - 1),
                GetMapTileOrNull(map, x + 1, y)
            };
        }

        private static Tile GetMapTileOrNull(Tile[,] map, int x, int y)
        {
            if (x > map.GetUpperBound(0) || x < map.GetLowerBound(0) ||
                y > map.GetUpperBound(1) || y < map.GetLowerBound(1))
            {
                return null;
            }

            return map[x, y];
        }

        public int GetCostToBuild()
        {
            int cost;
            switch (this.Defense)
            {
                case 0:
                case 1:
                case 2:
                    cost = 50;
                    break;
                case 3:
                    cost = 75;
                    break;
                case 4:
                    cost = 100;
                    break;
                case 5:
                    cost = 150;
                    break;
                case 6:
                    cost = 175;
                    break;
                case 7:
                    cost = 350;
                    break;
                case 8:
                    cost = 500;
                    break;
                case 9:
                    cost = 800;
                    break;
                default:
                    cost = int.MaxValue;
                    break;
            }

            return cost;
        }

        /// <summary>
        ///     Stake a claim for the given player
        /// </summary>
        /// <param name="player">Player to stake claim</param>
        public void Claim(Player player)
        {
            this.Claim(player, this.Tile);
        }

        internal void Claim(Player player, Tile tile)
        {
            if (player is null)
            {
                throw new ArgumentNullException(nameof(player));
            }

            if (tile is null)
            {
                throw new ArgumentNullException(nameof(tile));
            }

            // Ensure all armies are friendly in the city
            var cityArmies = this.MusterArmies();
            if (!cityArmies.TrueForAll(a => a.Clan == player.Clan))
            {
                throw new ArgumentException("Clan cannot claim a city when there are armies of another clan present.");
            }

            var previousPlayer = this.Player;

            // Claim the city
            this.Player = player;
            this.Clan = player.Clan;
            this.Tile = tile;
            var tiles = this.GetTiles();
            for (var i = 0; i < 4; i++)
            {
                if (tiles[i].City == null)
                {
                    throw new InvalidOperationException("Not able to claim as there is no city on this tile.");
                }

                tiles[i].City.Clan = player.Clan;
            }

            // Reset production
            this.Barracks.Reset();
            this.CancelIncomingProduction(previousPlayer);
        }

        private void CancelIncomingProduction(Player player)
        {
            if (player == null)
            {
                // Neutral city
                return;
            }

            var cities = player.GetCities();
            foreach (var otherCity in cities)
            {
                otherCity.Barracks.CancelDelivery(this);
            }
        }

        private void RerouteIncomingProduction(Player player)
        {
            if (player == null)
            {
                return;
            }

            foreach (var otherCity in player.GetCities().Where(city => city != this))
            {
                otherCity.Barracks.RerouteDeliveryToSource(this);
            }
        }

        /// <summary>
        ///     Start producing an army in the barracks.
        /// </summary>
        /// <param name="armyInfo"></param>
        /// <param name="destinationCity"></param>
        /// <returns></returns>
        internal bool ProduceArmy(ArmyInfo armyInfo, City destinationCity = null)
        {
            return this.Barracks.StartProduction(armyInfo, destinationCity);
        }

        public override string ToString()
        {
            return this.ShortName;
        }

        internal bool CanTraverse(Clan clan)
        {
            if (clan is null)
            {
                throw new ArgumentNullException(nameof(clan));
            }

            return this.Clan == clan;
        }

        internal bool CanTraverse(Army army)
        {
            if (army is null)
            {
                throw new ArgumentNullException(nameof(army));
            }

            return this.Clan == army.Clan;
        }

        public override bool Equals(object obj)
        {
            var other = obj as City;
            return other != null &&
                this.ShortName == other.ShortName &&
                this.Tile == other.Tile;
        }

        public override int GetHashCode()
        {
            return this.ShortName.GetHashCode();
        }
    }
}
