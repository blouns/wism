using System.Collections.Generic;
using Wism.Client.MapObjects;
using Wism.Client.Modules.Infos;

namespace Wism.Client.Core.Armies.TerrainTraversalStrategies
{
    /// <summary>
    ///     Composite traversal strategy to check if ANY of the given strategies
    ///     allow for the armies to traverse to a tile.
    /// </summary>
    public class CompositeTraversalStrategy : ITraversalStrategy
    {
        public CompositeTraversalStrategy(List<ITraversalStrategy> strategies)
        {
            this.Strategies = new List<ITraversalStrategy>(strategies);
        }

        public List<ITraversalStrategy> Strategies { get; set; }

        // Same order and short-circuit as List.Find, without a closure per tile check (pathing hot path).
        public bool CanTraverse(List<Army> armies, Tile tile, bool ignoreClan = false)
        {
            var strategies = this.Strategies;
            for (var i = 0; i < strategies.Count; i++)
            {
                if (strategies[i].CanTraverse(armies, tile, ignoreClan))
                {
                    return true;
                }
            }

            return false;
        }

        public bool CanTraverse(Clan clan, ArmyInfo armyInfo, Tile tile, bool ignoreClan = false)
        {
            var strategies = this.Strategies;
            for (var i = 0; i < strategies.Count; i++)
            {
                if (strategies[i].CanTraverse(clan, armyInfo, tile, ignoreClan))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        ///     Create the default traversal strategy
        /// </summary>
        /// <returns>Default traversal strategy</returns>
        public static CompositeTraversalStrategy CreateDefault()
        {
            return new CompositeTraversalStrategy(new List<ITraversalStrategy>
            {
                new StandardTraversalStrategy(),
                new HeroFlightTraversalStrategy(),
                new NavalTraversalStrategy()
            });
        }
    }
}