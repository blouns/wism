using System.Collections.Generic;
using System.Linq;
using Wism.Client.MapObjects;

namespace Wism.Client.Core.Armies.WarStrategies.CombatModifiers
{
    public static class ForceCombatModifier
    {
        // Clan terrain affinity belongs to the force, not once per army.
        public static int Attack(IEnumerable<Army> armies, Tile target)
        {
            var force = armies as IReadOnlyList<Army> ?? armies.ToArray();
            var sum = 0;
            for (var i = 0; i < force.Count; i++)
            {
                var a = force[i];
                var modifier = a.GetAttackModifier(target) - a.Clan.GetTerrainModifier(target);
                checked { sum += modifier; }
            }

            return sum + (force.Count == 0 ? 0 : force[0].Clan.GetTerrainModifier(target));
        }

        public static int Defense(IEnumerable<Army> armies, Tile target)
        {
            var force = armies as IReadOnlyList<Army> ?? armies.ToArray();
            var sum = 0;
            for (var i = 0; i < force.Count; i++)
            {
                var a = force[i];
                var modifier = a.GetDefenseModifier() - a.Clan.GetTerrainModifier(a.Tile);
                checked { sum += modifier; }
            }

            return sum + (force.Count == 0 ? 0 : force[0].Clan.GetTerrainModifier(target));
        }
    }
}