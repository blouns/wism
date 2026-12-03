using System.Collections.Generic;
using System.Linq;
using Wism.Client.Core;
using Wism.Client.MapObjects;

namespace Assets.Scripts.UI
{
    // A capture modal may retain a live selection, but must never recreate one.
    internal sealed class CaptureProductionSelection
    {
        private readonly Game game;
        private readonly Player player;
        private readonly int turn;
        private readonly City city;
        private readonly Tile tile;
        private readonly List<Army> armies;
        private bool invalidated;

        private CaptureProductionSelection(Game game, City city, List<Army> armies)
        {
            this.game = game;
            this.player = game.GetCurrentPlayer();
            this.turn = this.player.Turn;
            this.city = city;
            this.tile = armies[0].Tile;
            this.armies = new List<Army>(armies);
        }

        internal static CaptureProductionSelection TryCreate(City city, List<Army> attackers)
        {
            if (!Game.IsInitialized() || city == null || attackers == null) return null;
            var game = Game.Current;
            var selected = game.GetSelectedArmies();
            if (selected == null || selected.Count == 0 || selected.Any(army => !attackers.Contains(army)))
                return null;
            var selection = new CaptureProductionSelection(game, city, selected);
            return selection.CanPreserve() ? selection : null;
        }

        internal bool CanPreserve()
        {
            if (this.invalidated) return false;
            if (!Game.IsInitialized() || Game.Current != this.game)
            {
                this.invalidated = true;
                return false;
            }
            var selected = this.game.GetSelectedArmies();
            var valid = this.game.GameState == GameState.SelectedArmy &&
                this.game.GetCurrentPlayer() == this.player && this.player.IsHuman && !this.player.IsDead &&
                this.player.Turn == this.turn && this.city.Player == this.player &&
                this.tile != null && this.tile.City == this.city &&
                selected != null && selected.Count == this.armies.Count &&
                !selected.Except(this.armies).Any() &&
                this.armies.All(army => !army.IsDead && army.Player == this.player &&
                    army.Tile == this.tile && this.tile.GetAllArmies().Contains(army)) &&
                this.armies.Any(army => !army.IsDefending && army.MovesRemaining > 0);
            if (!valid) this.invalidated = true;
            return valid;
        }
    }
}
