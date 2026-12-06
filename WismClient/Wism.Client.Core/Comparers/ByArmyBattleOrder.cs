using System;
using System.Collections.Generic;
using Wism.Client.Core;
using Wism.Client.MapObjects;

namespace Wism.Client.Comparers
{
    public class ByArmyBattleOrder : Comparer<Army>
    {
        private readonly Tile battlefieldTile;

        public ByArmyBattleOrder(Tile target)
        {
            this.battlefieldTile = target;
        }

        public override int Compare(Army x, Army y)
        {
            if (ReferenceEquals(x, y)) return 0;
            var xIsNavy = x.CanFloat && !x.CanWalk && !x.CanFly;
            var yIsNavy = y.CanFloat && !y.CanWalk && !y.CanFly;
            if (xIsNavy != yIsNavy) return xIsNavy ? 1 : -1;

            var compare = 0;

            // Heros stack to bottom
            if (x is Hero && !(y is Hero))
            {
                compare = 1;
            }
            else if (y is Hero)
            {
                compare = -1;
            }
            // Specials are next to last
            else if (x.IsSpecial() && !y.IsSpecial())
            {
                compare = 1;
            }
            else if (y.IsSpecial())
            {
                compare = -1;
            }
            // Flying is next
            else if (x.CanFly && !y.CanFly)
            {
                compare = 1;
            }
            else if (y.CanFly)
            {
                compare = -1;
            }

            // Tie-breakers
            if (compare == 0)
            {
                // Differentiate on modified battlefield strength
                var modifiedStrengthX = this.GetModifiedStrength(x);
                var modifiedStrengthY = this.GetModifiedStrength(y);

                // Stack in reverse order of strength
                compare = modifiedStrengthX.CompareTo(modifiedStrengthY);
            }

            if (compare == 0)
            {
                // Differentiate on Moves
                compare = x.MovesRemaining.CompareTo(y.MovesRemaining);
            }

            if (compare == 0)
            {
                // Differentiate on ID for consistency
                compare = x.Id.CompareTo(y.Id);
            }

            return compare;
        }

        // A sort does not change the board, so each army's strength is computed once per comparer
        // instead of on every comparison. The per-thread buffer belongs to the last comparer that
        // used it; switching owner discards entries, so a value never crosses comparers or tiles.
        private const int MaxCachedStrengths = 32;
        [ThreadStatic] private static Army[] cachedArmies;
        [ThreadStatic] private static int[] cachedStrengths;
        [ThreadStatic] private static int cachedCount;
        [ThreadStatic] private static ByArmyBattleOrder cacheOwner;

        private int GetModifiedStrength(Army army)
        {
            if (!ReferenceEquals(cacheOwner, this))
            {
                if (cachedArmies == null)
                {
                    cachedArmies = new Army[MaxCachedStrengths];
                    cachedStrengths = new int[MaxCachedStrengths];
                }
                else
                {
                    Array.Clear(cachedArmies, 0, cachedCount);
                }

                cachedCount = 0;
                cacheOwner = this;
            }

            var armies = cachedArmies;
            for (var i = 0; i < cachedCount; i++)
            {
                if (ReferenceEquals(armies[i], army)) return cachedStrengths[i];
            }

            var strength = army.GetAttackModifier(this.battlefieldTile) + army.Strength + army.GetTerrainCombatModifier(this.battlefieldTile);
            if (cachedCount < MaxCachedStrengths)
            {
                armies[cachedCount] = army;
                cachedStrengths[cachedCount] = strength;
                cachedCount++;
            }

            return strength;
        }
    }
}
