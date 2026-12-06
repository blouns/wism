using System.Collections.Generic;
using System.Linq;
using Wism.Client.MapObjects;

namespace Wism.Client.Core.Armies.WarStrategies.CombatModifiers
{
    /// <summary>
    ///     Defending Force Combat Modifier (DFCM) — per-army contribution.
    ///     Mirrors AFCM structure: hero strength, flying, special, command items, and
    ///     terrain affinity for the clan defending on their current tile.
    ///     City/tower defense bonuses are tile-level and are added once in DefaultWarStrategy,
    ///     not here.
    /// </summary>
    internal class DefendingForceCombatModifer : ICombatModifier
    {
        public int Calculate(Army defender, Tile tile, int modifier = 0)
        {
            var modifiers = AttackingForceCombatModifier.StandardModifiers;
            var sum = 0;
            for (var i = 0; i < modifiers.Length; i++)
            {
                sum += modifiers[i].Calculate(defender, tile, 0);
            }

            return modifier + sum;
        }
    }
}
