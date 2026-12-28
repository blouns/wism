using System.Collections.Generic;
using System.Linq;
using Wism.Client.AI.Framework;
using Wism.Client.AI.Services;
using Wism.Client.Commands;
using Wism.Client.Common;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Pathing;

namespace Wism.Client.AI.Tactical
{
    public class RallyModule : ITacticalModule
    {
        private const double AdjacentRallyUtility = 2.5;
        private const double TravelRallyUtility = 1.0;

        private readonly ArmyController armyController;
        private readonly IPathingStrategy pathingStrategy;
        private readonly GarrisonPolicy garrisonPolicy;
        private readonly IWismLogger logger;

        public RallyModule(
            ArmyController armyController,
            IPathingStrategy pathingStrategy,
            GarrisonPolicy garrisonPolicy,
            IWismLogger logger)
        {
            this.armyController = armyController;
            this.pathingStrategy = pathingStrategy;
            this.garrisonPolicy = garrisonPolicy;
            this.logger = logger;
        }

        public IEnumerable<IBid> GenerateBids(World world)
        {
            var bids = new List<IBid>();
            var player = Game.Current.GetCurrentPlayer();
            if (player == null)
            {
                return bids;
            }

            var stacks = GetMobileStacks(GetFriendlyStacks(player));
            foreach (var residentStack in stacks)
            {
                var stack = residentStack.Where(army => army.MovesRemaining > 0).ToList();
                var target = FindRallyTarget(stack, stacks);
                if (target == null)
                {
                    continue;
                }

                var distance = AiUtilities.GetManhattanDistance(stack[0].Tile, target.Tile);
                var utility = distance <= 1
                    ? AdjacentRallyUtility
                    : TravelRallyUtility / (distance + 1);

                if (Log.InformationEnabled)
                    logger.LogInformation(
                        $"[Rally] Bidding stack at ({stack[0].Tile.X},{stack[0].Tile.Y}) to rally at ({target.Tile.X},{target.Tile.Y}) with utility {utility:0.000}.");
                bids.Add(new StrategicBid(
                    stack,
                    this,
                    utility,
                    "Recover",
                    targetX: target.Tile.X,
                    targetY: target.Tile.Y));
            }

            return bids;
        }

        public IEnumerable<ICommandAction> GenerateCommands(List<Army> armies, World world)
        {
            var commands = new List<ICommandAction>();
            if (armies == null || armies.Count == 0)
            {
                return commands;
            }

            armies = this.garrisonPolicy.GetMobileArmies(armies
                .Where(army => army != null && !army.IsDead && army.Tile != null && army.MovesRemaining > 0).ToList());
            if (armies.Count == 0)
            {
                return commands;
            }

            var stacks = GetMobileStacks(GetFriendlyStacks(armies[0].Player));
            var target = FindRallyTarget(armies, stacks);
            if (target == null)
            {
                return commands;
            }

            var path = target.Path;

            if (Log.InformationEnabled)
                logger.LogInformation(
                    $"[Rally] Moving stack at ({armies[0].Tile.X},{armies[0].Tile.Y}) toward friendly stack at ({target.Tile.X},{target.Tile.Y}) via ({path[1].X},{path[1].Y}).");
            AiUtilities.GenerateMoveCommands(this.armyController, armies, commands, target.Tile, path, this.logger);
            return commands;
        }

        private static List<List<Army>> GetFriendlyStacks(Player player)
        {
            return player.GetArmies()
                .Where(army => army != null && !army.IsDead && army.Tile != null)
                .GroupBy(army => army.Tile)
                .Select(group => group.ToList())
                .ToList();
        }

        private List<List<Army>> GetMobileStacks(List<List<Army>> stacks)
        {
            // Eligibility is stable during one bid/command calculation. Rebuild
            // on every call so movement, casualties and production are observed.
            // Copy each list: the no-reserve policy can return its input directly.
            // Exhausted receivers remain eligible for incoming reinforcements.
            return stacks.Select(stack => this.garrisonPolicy.GetMobileArmies(stack).ToList())
                .Where(stack => stack.Count > 0)
                .ToList();
        }

        private RallyTarget FindRallyTarget(List<Army> armies, List<List<Army>> stacks)
        {
            if (armies == null || armies.Count == 0 || stacks == null || stacks.Count == 0)
            {
                return null;
            }

            var origin = armies[0].Tile;
            var residents = stacks.FirstOrDefault(stack => stack[0].Tile == origin);
            var residentCount = residents?.Count ?? armies.Count;
            // Do not undo an assembly by sending only its fresh members toward
            // another rendezvous while the rest of the mobile group is exhausted.
            // Combat, capture and defense specialists still decide their own work;
            // reserved city defenders have already been removed from these stacks.
            if (residents != null && residents.Any(army => army.MovesRemaining <= 0))
                return null;
            // Keep arrivals on the approach to a defended enemy city.
            // Local merges and other orders remain available. Fresh troops
            // can resume long-range regrouping next turn.
            var keepApproach = armies.Any(a => a.MovesRemaining < a.Moves) &&
                BesideDefendedCity(origin, armies[0].Player);
            // Strictly increasing size, then stable tile order, prevents reciprocal rendezvous.
            var candidates = stacks
                // A fixed city garrison cannot reinforce an assault. Counting it
                // as a rally force sends mobile units home without forming a
                // larger mobile stack, which can repeat on every siege approach.
                .Where(stack => stack.Count > residentCount ||
                    (stack.Count == residentCount &&
                     (stack[0].Tile.X < origin.X || (stack[0].Tile.X == origin.X && stack[0].Tile.Y < origin.Y))))
                .Where(stack => stack[0].Tile != origin)
                .Where(stack => !keepApproach || origin.IsNeighbor(stack[0].Tile))
                .Where(stack => stack[0].Tile.HasRoom(armies.Count))
                .Where(stack => stack[0].Tile.CanTraverseHere(armies))
                .Select(stack => new RallyTarget(
                    stack[0].Tile,
                    stack.Count,
                    AiUtilities.GetManhattanDistance(origin, stack[0].Tile)))
                // Complete an available cardinal-neighbor merge before choosing a remote
                // receiver only for its larger size. Travel choices retain their
                // existing ordering and every candidate still passes route checks.
                .OrderBy(target => target.Distance <= 1 ? 0 : 1)
                .ThenByDescending(target => target.StackSize)
                .ThenBy(target => target.Distance)
                .ThenBy(target => target.Tile.X)
                .ThenBy(target => target.Tile.Y);

            // The built-in routers share the same weighted search. Each candidate
            // changes only its destination. Keep the search local to this stack
            // and this decision so later moves and terrain changes are visible.
            var router = this.pathingStrategy?.GetType();
            var routes = router == typeof(AStarPathingStrategy) || router == typeof(DijkstraPathingStrategy)
                ? new DijkstraPathingStrategy().CreateSourceTree(World.Current.Map, armies, ignoreClan: false)
                : null;
            try
            {
                foreach (var target in candidates)
                {
                    IList<Tile> path;
                    if (routes == null || !routes.TryFindRoute(target.Tile, out path, out _))
                    {
                        this.pathingStrategy.FindShortestRoute(World.Current.Map, armies, target.Tile,
                            out path, out _, ignoreClan: false);
                    }
                    if (path == null || path.Count <= 1 || path[1] == null || !path[1].CanTraverseHere(armies) ||
                        !path[1].HasRoom(armies.Count) ||
                        path[1].GetAllArmies().Any(army => army.Clan != armies[0].Clan))
                        continue;

                    // Do not spend movement approaching a known downstream capacity blockage.
                    // Recheck on each decision so a cleared route becomes eligible again.
                    if (path.Skip(1).Any(tile => tile == null || !tile.HasRoom(armies.Count)))
                        continue;

                    var movable = Game.Current.MovementCoordinator.GetArmiesWithApplicableMoves(armies, path[1]);
                    if (!Game.Current.MovementCoordinator.HasSufficientMovesAdjacentTile(movable, path[1]))
                        continue;

                    target.Path = path;
                    return target;
                }

                return null;
            }
            finally
            {
                routes?.Release();
            }
        }

        private static bool BesideDefendedCity(Tile origin, Player player)
        {
            if (origin.HasCity()) return false;
            var map = World.Current.Map;
            for (var x = origin.X - 1; x <= origin.X + 1; x++)
            for (var y = origin.Y - 1; y <= origin.Y + 1; y++)
            {
                if (x < 0 || y < 0 || x >= map.GetLength(0) || y >= map.GetLength(1))
                    continue;
                var city = map[x, y]?.City;
                if (city != null && city.Player != player && city.MusterArmies().Count > 0)
                    return true;
            }
            return false;
        }

        private class RallyTarget
        {
            public RallyTarget(Tile tile, int stackSize, int distance)
            {
                this.Tile = tile;
                this.StackSize = stackSize;
                this.Distance = distance;
            }

            public Tile Tile { get; }

            public int StackSize { get; }

            public int Distance { get; }

            public IList<Tile> Path { get; set; }
        }
    }
}
