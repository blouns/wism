using Assets.Scripts.Tilemaps;
using Assets.Scripts.Tiles;
using UnityEngine;
using Wism.Client.Core;
using Wism.Client.MapObjects;

namespace Assets.Scripts.Managers
{
    public class CityManager : MonoBehaviour
    {
        [SerializeField]
        private CityTile[] cityTiles;

        [SerializeField]
        private CityTile neutralCityTile;

        [SerializeField]
        private RuinsTile ruinsTile;

        private WorldTilemap worldTilemap;
        private bool isInitialized;

        private UnityManager unityManager;

        public void Start()
        {
            this.unityManager = GetComponentInParent<UnityManager>();
            Initialize();
        }

        public void Initialize()
        {
            this.isInitialized = true;
        }

        public void Reset()
        {
            EnsureWorldTilemap();

            // Reset all cities to neutral
            foreach (var city in World.Current.GetCities())
            {
                SetNeutralCityTile(city.Tile.X, city.Tile.Y);
                SetNeutralCityTile(city.Tile.X + 1, city.Tile.Y);
                SetNeutralCityTile(city.Tile.X, city.Tile.Y - 1);
                SetNeutralCityTile(city.Tile.X + 1, city.Tile.Y - 1);
            }

            // Set ownership for Player-owned cities
            foreach (var player in Game.Current.Players)
            {
                foreach (var city in player.GetCities())
                {
                    // Draw city from top-left
                    SetCityTile(city.Tile.X, city.Tile.Y, player.Clan.ShortName);
                    SetCityTile(city.Tile.X + 1, city.Tile.Y, player.Clan.ShortName);
                    SetCityTile(city.Tile.X, city.Tile.Y - 1, player.Clan.ShortName);
                    SetCityTile(city.Tile.X + 1, city.Tile.Y - 1, player.Clan.ShortName);
                }
            }
        }

        public void Raze(City city)
        {
            EnsureWorldTilemap();

            SetRuinsTile(city.Tile.X, city.Tile.Y);
            SetRuinsTile(city.Tile.X + 1, city.Tile.Y);
            SetRuinsTile(city.Tile.X, city.Tile.Y - 1);
            SetRuinsTile(city.Tile.X + 1, city.Tile.Y - 1);
        }

        public void FixedUpdate()
        {
            if (!IsInitialized())
            {
                return;
            }

            DrawCities();
        }

        private bool IsInitialized()
        {
            return this.isInitialized && Game.IsInitialized() &&
                (this.unityManager == null || !this.unityManager.AwaitingInitialLoad);
        }

        public void DrawCities()
        {
            EnsureWorldTilemap();

            // Draw player-owned cities
            foreach (var player in Game.Current.Players)
            {
                foreach (var city in player.GetCities())
                {
                    var cityTile = FindCityTile(player.Clan.ShortName);
                    SetCityTileIfChanged(city.Tile.X, city.Tile.Y, cityTile);
                    SetCityTileIfChanged(city.Tile.X + 1, city.Tile.Y, cityTile);
                    SetCityTileIfChanged(city.Tile.X, city.Tile.Y - 1, cityTile);
                    SetCityTileIfChanged(city.Tile.X + 1, city.Tile.Y - 1, cityTile);
                }
            }
        }

        private void SetCityTileIfChanged(int x, int y, CityTile cityTile)
        {
            var worldVector = this.worldTilemap.ConvertGameToUnityVector(x, y);
            var tilemap = this.worldTilemap.GetTilemap();
            // Read the actual cell so load/reset and external tile writes cannot stale a cache.
            if (tilemap.GetTile(tilemap.WorldToCell(worldVector)) == cityTile)
            {
                return;
            }

            this.worldTilemap.SetTile(worldVector, cityTile);
            this.worldTilemap.RefreshTile(worldVector);
        }

        internal void SetCityTile(int x, int y, string clanName)
        {
            var worldVector = this.worldTilemap.ConvertGameToUnityVector(x, y);
            var cityTile = FindCityTile(clanName);
            this.worldTilemap.SetTile(worldVector, cityTile);
            this.worldTilemap.RefreshTile(worldVector);
        }

        private void SetNeutralCityTile(int x, int y)
        {
            var worldVector = this.worldTilemap.ConvertGameToUnityVector(x, y);
            this.worldTilemap.SetTile(worldVector, this.neutralCityTile);
            this.worldTilemap.RefreshTile(worldVector);
        }

        /// <summary>
        /// Find a city by clan
        /// </summary>
        /// <param name="clanName">Clan to assign to the city or "neutral"</param>
        /// <returns>City matching the clan if found; otherwise Neutral city</returns>
        private CityTile FindCityTile(string clanName)
        {
            clanName = Wism.Client.Modules.ModFactory.FindClanInfo(clanName)?.ArtworkClanName ?? clanName;
            var returnTile = this.neutralCityTile;

            for (int i = 0; i < this.cityTiles.Length; i++)
            {
                string tileShortName = this.cityTiles[i].name.ToLowerInvariant();
                if (tileShortName.Contains(clanName.ToLowerInvariant()))
                {
                    returnTile = this.cityTiles[i];
                    break;
                }
            }

            return returnTile;
        }

        private void SetRuinsTile(int x, int y)
        {
            var worldVector = this.worldTilemap.ConvertGameToUnityVector(x, y);
            if (this.ruinsTile == null)
            {
                Debug.LogError("CityManager cannot draw razed city ruins because no RuinsTile asset is assigned.");
                return;
            }

            this.worldTilemap.SetTile(worldVector, this.ruinsTile);
            this.worldTilemap.RefreshTile(worldVector);
        }

        private void EnsureWorldTilemap()
        {
            if (this.worldTilemap != null)
            {
                return;
            }

            this.worldTilemap = GameObject.FindGameObjectWithTag("WorldTilemap")
                .GetComponent<WorldTilemap>();
        }
    }
}
