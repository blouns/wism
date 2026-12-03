using System;
using Wism.Client.Core;
using Wism.Client.MapObjects;

namespace Assets.Scripts.UI
{
    /// <summary>
    /// Outlines the city named by the visible new-hero offer/announcement on the main
    /// minimap, through the HUD MinimapCityOverlay's existing RouteDirections channel (both
    /// outline bits). It installs only when no other surface owns that channel, and it removes
    /// only its own delegate, so a production vector outline set later is never erased. Cleanup is
    /// bound to the owner that showed it, so an older announcement cannot clear a newer one. The delegate is inert once the game or the city's standing changes (load/reset).
    /// </summary>
    public static class HeroCityMarker
    {
        public const int OutlineBits = 3;

        private static MinimapCityOverlay overlay;
        private static Func<City, int> directions;
        private static City markedCity;
        private static object owner;
        private static Game markedGame;

        /// <summary>
        /// The city currently outlined, or null. Null once the marker's delegate was replaced,
        /// or once the game it was shown in is unloaded or replaced.
        /// </summary>
        public static City MarkedCity =>
            overlay != null && directions != null && overlay.RouteDirections == directions &&
            Game.IsInitialized() && ReferenceEquals(Game.Current, markedGame) ? markedCity : null;

        /// <summary>The object that showed the current marker (e.g. its RecruitHeroCommand).</summary>
        public static object Owner => MarkedCity != null ? owner : null;

        /// <summary>
        /// Outlines the city for the given owner. A previous marker (any owner) is replaced.
        /// Returns false when another surface owns the outline channel.
        /// </summary>
        public static bool Show(City city, object showOwner)
        {
            if (showOwner == null) throw new ArgumentNullException(nameof(showOwner));
            ClearAny();
            if (city == null || !Game.IsInitialized()) return false;
            var minimap = UnityUtilities.GameObjectHardFind("Minimap");
            var target = minimap != null ? minimap.GetComponentInChildren<MinimapCityOverlay>(true) : null;
            if (target == null || target.RouteDirections != null) return false;

            var game = Game.Current;
            Func<City, int> mine = candidate =>
                ReferenceEquals(candidate, city) && Game.IsInitialized() && ReferenceEquals(Game.Current, game) &&
                city.Tile != null && ReferenceEquals(city.Tile.City, city) ? OutlineBits : 0;
            overlay = target;
            directions = mine;
            markedCity = city;
            owner = showOwner;
            markedGame = game;
            target.RouteDirections = mine;
            target.Refresh();
            return true;
        }

        /// <summary>
        /// Removes the marker only if it was shown by this owner and still owns the channel:
        /// an older owner can never clear a newer hero's marker or a foreign delegate.
        /// </summary>
        public static void Clear(object clearOwner)
        {
            if (clearOwner == null || !ReferenceEquals(owner, clearOwner)) return;
            ClearAny();
        }

        /// <summary>Reset/load/destroy: drops whatever this marker owns, never a foreign delegate.</summary>
        public static void ClearAny()
        {
            var target = overlay;
            var mine = directions;
            overlay = null;
            directions = null;
            markedCity = null;
            owner = null;
            markedGame = null;
            if (target == null || mine == null || target.RouteDirections != mine) return;
            target.RouteDirections = null;
            target.Refresh();
        }
    }
}
