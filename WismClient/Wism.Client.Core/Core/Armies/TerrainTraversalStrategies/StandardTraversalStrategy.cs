using System;
using System.Collections.Generic;
using Wism.Client.MapObjects;
using Wism.Client.Modules.Infos;

namespace Wism.Client.Core.Armies.TerrainTraversalStrategies
{
    public class StandardTraversalStrategy : ITraversalStrategy
    {
        public bool CanTraverse(List<Army> armies, Tile tile, bool ignoreClan = false)
        {
            if (armies is null)
            {
                throw new ArgumentNullException(nameof(armies));
            }

            if (armies.Count == 0)
            {
                throw new ArgumentOutOfRangeException(nameof(armies), "Must have at least one Army to traverse.");
            }

            if (tile is null)
            {
                throw new ArgumentNullException(nameof(tile));
            }

            // Same order and short-circuit as TrueForAll, without a closure per tile check.
            for (var i = 0; i < armies.Count; i++)
            {
                var army = armies[i];
                if (!this.CanTraverse(army.Clan, army.Info, tile, ignoreClan))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>
        ///     Check if the army info can move onto this tile
        /// </summary>
        /// <param name="clan">Clan of the army</param>
        /// <param name="armyInfo">Army kind</param>
        /// <param name="targetTile">Destination</param>
        /// <returns>True if the army can move here; otherwise, false</returns>
        public bool CanTraverse(Clan clan, ArmyInfo armyInfo, Tile targetTile, bool ignoreClan = false)
        {
            if (clan is null)
            {
                throw new ArgumentNullException(nameof(clan));
            }

            if (armyInfo is null)
            {
                throw new ArgumentNullException(nameof(armyInfo));
            }

            if (targetTile is null)
            {
                throw new ArgumentNullException(nameof(targetTile));
            }

            var canTraverse = true;
            if (targetTile.HasCity() && !ignoreClan)
            {
                canTraverse = targetTile.City.CanTraverse(clan);
            }

            canTraverse &= targetTile.Terrain.CanTraverse(armyInfo.CanWalk, armyInfo.CanFloat, armyInfo.CanFly);

            return canTraverse;
        }
    }
}