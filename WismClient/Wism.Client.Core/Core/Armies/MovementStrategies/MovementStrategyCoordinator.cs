using System;
using System.Collections.Generic;
using System.Linq;
using Wism.Client.Core.Armies.MovementStrategies;
using Wism.Client.MapObjects;

namespace Wism.Client.Core.Armies
{
    /// <summary>
    ///     Class that can determine which armies should be included when
    ///     counting moves along a path.
    /// </summary>
    /// <remarks>
    ///     Example:
    ///     An army riding in a boat should not have its moves counted while
    ///     the boat is moving--only the boats moves will are applicable.
    /// </remarks>
    public class MovementStrategyCoordinator
    {
        public MovementStrategyCoordinator(List<IMovementStrategy> strategies)
        {
            this.Strategies = strategies ?? throw new ArgumentNullException(nameof(strategies));
        }

        public List<IMovementStrategy> Strategies { get; }

        public static MovementStrategyCoordinator CreateDefault()
        {
            return new MovementStrategyCoordinator(new List<IMovementStrategy>
            {
                new NavalMovementStrategy(),
                new HeroFlightMovementStrategy(),
                new StandardMovementStrategy()
            });
        }

        /// <summary>
        ///     Gets armies whose moves are applicable to moving to the next tile.
        /// </summary>
        /// <param name="armiesToMove">Armies to move</param>
        /// <param name="nextTile">Next tile along the path</param>
        /// <returns>Armies whose moves should be included.</returns>
        /// <remarks>
        ///     Example:
        ///     An army riding in a boat should not have its moves counted while
        ///     the boat is moving--only the boats moves will are applicable.
        /// </remarks>
        public List<Army> GetArmiesWithApplicableMoves(List<Army> armiesToMove, Tile nextTile)
        {
            if (armiesToMove is null)
            {
                throw new ArgumentNullException(nameof(armiesToMove));
            }

            if (nextTile is null)
            {
                throw new ArgumentNullException(nameof(nextTile));
            }

            foreach (var strategy in this.Strategies)
            {
                if (strategy.IsRelevant(armiesToMove, nextTile))
                {
                    return strategy.GetArmiesWithApplicableMoves(armiesToMove);
                }
            }

            throw new ArgumentException("No movement strategies found armies with applicable moves.");
        }

        /// <summary>
        ///     Check that armies have sufficient moves to reach adjacent tile.
        /// </summary>
        /// <param name="armiesToMove">Armies to move</param>
        /// <param name="targetTile">Adjacent target tile</param>
        /// <returns></returns>
        public bool HasSufficientMovesAdjacentTile(List<Army> armiesWithMovesThatMatter, Tile targetTile)
        {
            if (armiesWithMovesThatMatter is null)
            {
                throw new ArgumentNullException(nameof(armiesWithMovesThatMatter));
            }

            if (targetTile is null)
            {
                throw new ArgumentNullException(nameof(targetTile));
            }

            return this.GetArmiesWithApplicableMoves(armiesWithMovesThatMatter, targetTile)
                .All(army => army.MovesRemaining >= this.GetMovementCost(armiesWithMovesThatMatter, army, targetTile));
        }

        public int GetMovementCost(List<Army> armies, Army army, Tile tile)
        {
            return this.GetMovementCost(army, tile, this.IsMountedFlightTile(armies, tile));
        }

        /// <summary>
        ///     Maximum per-army cost to enter <paramref name="tile" />, evaluating the stack-wide
        ///     mounted-flight rule once instead of once per army. Same result and exceptions as
        ///     <c>applicable.Max(a => GetMovementCost(armies, a, tile))</c>.
        /// </summary>
        internal int GetMaxMovementCost(List<Army> armies, List<Army> applicable, Tile tile)
        {
            if (applicable.Count == 0)
            {
                return applicable.Max(army => 0);
            }

            var mountedFlight = this.IsMountedFlightTile(armies, tile);
            var max = int.MinValue;
            foreach (var army in applicable)
            {
                var cost = this.GetMovementCost(army, tile, mountedFlight);
                if (cost > max)
                {
                    max = cost;
                }
            }

            return max;
        }

        private int GetMovementCost(Army army, Tile tile, bool mountedFlight)
        {
            if (mountedFlight && army.CanFly && Game.CurrentOrNull?.IsImportedClassic != true)
                return tile.HasCity() || tile.Terrain.ShortName == "Road" || tile.Terrain.ShortName == "Castle" ? 1 : 2;
            return army.GetEffectiveMovementCost(tile);
        }

        // Only the selected built-in mounted-flight rule changes carrier cost.
        // Custom movement strategies retain their existing cost contract.
        private bool IsMountedFlightTile(List<Army> armies, Tile tile)
        {
            return this.Strategies.Count == 3 &&
                   this.Strategies[0].GetType() == typeof(NavalMovementStrategy) &&
                   this.Strategies[1].GetType() == typeof(HeroFlightMovementStrategy) &&
                   this.Strategies[2].GetType() == typeof(StandardMovementStrategy) &&
                   armies.All(a => a.GetType() == typeof(Army) || a.GetType() == typeof(Hero)) &&
                   !this.Strategies[0].IsRelevant(armies, tile) && this.Strategies[1].IsRelevant(armies, tile);
        }

        /// <summary>
        ///     Check that armies have sufficient moves to reach the target tile along a given path.
        /// </summary>
        /// <param name="armiesWithApplicableMoves">Armies with applicable moves</param>
        /// <param name="path">Path to target</param>
        /// <param name="targetTile">Target tile along path</param>
        /// <returns></returns>
        public bool HasSufficientMovesPath(List<Army> armiesWithApplicableMoves, List<Tile> path, Tile targetTile)
        {
            var remaining = armiesWithApplicableMoves.ToDictionary(army => army, army => army.MovesRemaining);
            for (var i = 1; i < path.Count; i++)
            {
                var tile = path[i];
                if (this.GetArmiesWithApplicableMoves(armiesWithApplicableMoves, tile)
                    .Any(army => remaining[army] < this.GetMovementCost(armiesWithApplicableMoves, army, tile))) return false;
                foreach (var army in armiesWithApplicableMoves)
                    remaining[army] = Math.Max(0, remaining[army] - this.GetMovementCost(armiesWithApplicableMoves, army, tile));
                if (tile == targetTile) return true;
            }
            throw new ArgumentOutOfRangeException(nameof(targetTile));
        }

        public int GetEffectiveMovesRemaining(List<Army> armiesWithApplicableMoves)
        {
            return armiesWithApplicableMoves.Min(a => a.MovesRemaining);
        }

        public int GetMovesToTarget(List<Army> armiesWithApplicableMoves, List<Tile> path, Tile targetTile)
        {
            var moves = 0;

            // Start at 1 as path includes starting position
            var targetReached = false;
            for (var i = 1; i < path.Count; i++)
            {
                var tile = path[i];
                // Use effective cost for the slowest (highest-cost) army in the stack
                moves += this.GetArmiesWithApplicableMoves(armiesWithApplicableMoves, tile)
                    .Max(a => this.GetMovementCost(armiesWithApplicableMoves, a, tile));
                if (tile == targetTile)
                {
                    targetReached = true;
                    break;
                }
            }

            if (!targetReached)
            {
                throw new ArgumentOutOfRangeException(nameof(targetTile));
            }

            return moves;
        }

        public IList<Tile> FindPath(List<Army> armiesWithApplicableMoves, Tile targetTile, ref int distance,
            bool ignoreClan = false)
        {
            if (armiesWithApplicableMoves is null)
            {
                throw new ArgumentNullException(nameof(armiesWithApplicableMoves));
            }

            if (targetTile is null)
            {
                throw new ArgumentNullException(nameof(targetTile));
            }

            IList<Tile> path;

            // Calculate the shortest route
            var pathingStrategy = Game.Current.PathingStrategy;
            pathingStrategy.FindShortestRoute(World.Current.Map, armiesWithApplicableMoves, targetTile, out path, out _,
                ignoreClan);

            if (path == null || path.Count == 0)
            {
                // Impossible route
                distance = 0;
                path = null;
            }

            return path;
        }

        private static bool NoPath(IList<Tile> myPath)
        {
            return myPath == null;
        }

        private static bool AtDestination(IList<Tile> path)
        {
            return path != null && path.Count == 1;
        }
    }
}
