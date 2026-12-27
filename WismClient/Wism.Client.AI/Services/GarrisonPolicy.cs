using System;
using System.Collections.Generic;
using System.Linq;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Pathing;

namespace Wism.Client.AI.Services
{
    public class GarrisonPolicy
    {
        public static readonly GarrisonPolicy None = new GarrisonPolicy(0);
        private const int OwnedCityThreatRadius = 6;
        private const int MaximumProductionReserve = 3;

        private readonly int minimumOwnedCityDefenders;
        private Dictionary<(City City, Player Player, int Turns), bool> decisionThreats;
        private Dictionary<Player, HashSet<Army>> decisionRoutineReserves;

        public GarrisonPolicy()
            : this(1)
        {
        }

        private GarrisonPolicy(int minimumOwnedCityDefenders)
        {
            this.minimumOwnedCityDefenders = minimumOwnedCityDefenders;
        }

        // Scope only command planning; dispose before any command changes the world.
        public IDisposable BeginDecision()
        {
            if (this.decisionThreats != null)
            {
                throw new InvalidOperationException("A garrison decision is already active.");
            }

            this.decisionThreats = new Dictionary<(City, Player, int), bool>();
            this.decisionRoutineReserves = new Dictionary<Player, HashSet<Army>>();
            return new DecisionScope(this);
        }

        private sealed class DecisionScope : IDisposable
        {
            private GarrisonPolicy policy;

            public DecisionScope(GarrisonPolicy policy) { this.policy = policy; }

            public void Dispose()
            {
                if (this.policy == null) return;
                this.policy.decisionThreats = null;
                this.policy.decisionRoutineReserves = null;
                this.policy = null;
            }
        }

        public List<Army> GetMobileArmies(List<Army> stack)
        {
            if (stack == null || stack.Count == 0)
            {
                return new List<Army>();
            }

            if (this.minimumOwnedCityDefenders <= 0)
            {
                return stack;
            }

            var origin = stack[0].Tile;
            var player = stack[0].Player;
            var city = origin?.City;
            if (origin == null || player == null || city == null || city.Clan != player.Clan)
            {
                return stack;
            }

            var routineReserves = this.GetRoutineReserves(player);
            // Every later branch retains these armies regardless of threat.
            // Avoid legal-route searches when this stack has no mobile remainder.
            if (stack.All(routineReserves.Contains))
            {
                return new List<Army>();
            }

            var nearbyEnemies = CountNearbyEnemies(player, origin);
            // Selected residents are visiting armies, but still defend the city.
            var friendlyCityArmies = city.GetTiles()
                .SelectMany(tile => tile.GetAllArmies())
                .Distinct()
                .Where(army => army.Player == player)
                .ToList();
            // Losing a capital moves the capital flag. Its original clan still
            // needs to cover the home city after a recapture.
            if (friendlyCityArmies.Count <= 2 && IsHomeCity(city, player) &&
                friendlyCityArmies.Any(a => a is Hero) &&
                (friendlyCityArmies.Count == 1 || !this.CanEnemyReachCity(city, player, 1)) &&
                this.CanEnemyReachCity(city, player, 2))
            {
                // Evaluate all residents, not just this bidding stack. The hero
                // can release a faster expedition, then yield to slower relief.
                var guard = friendlyCityArmies.OrderBy(a => a.Moves)
                    .ThenBy(a => a is Hero).ThenBy(a => a.Id).First();
                return stack.Where(a => a != guard && !routineReserves.Contains(a)).ToList();
            }

            // A fast enemy can threaten a city from beyond the local radius.
            // A sole defender needs one reaction turn before an approaching enemy
            // arrives. Spare defenders retain the existing one-turn horizon.
            // Check renewed movement only when it can change the reserve decision.
            var reachableThreat = (nearbyEnemies == 0 ||
                (city == player.Capitol && friendlyCityArmies.Count == 1)) &&
                this.CanEnemyReachCity(city, player, friendlyCityArmies.Count == 1 ? 2 : 1);
            if (city == player.Capitol && friendlyCityArmies.Count == 1 &&
                reachableThreat)
            {
                return stack.Where(army => army != friendlyCityArmies[0]).ToList();
            }

            if (nearbyEnemies == 0 && !reachableThreat)
            {
                return stack.Where(army => !routineReserves.Contains(army)).ToList();
            }

            var reservableDefenders = friendlyCityArmies
                .Where(army => !(army is Hero))
                .ToList();
            var productionReserve = GetProductionReserve(city);
            var reserveTarget = System.Math.Max(this.minimumOwnedCityDefenders,
                System.Math.Min(nearbyEnemies, productionReserve));
            var reserved = new HashSet<Army>(reservableDefenders.Where(routineReserves.Contains));
            var reserveCount = System.Math.Min(System.Math.Max(reserveTarget, reserved.Count), reservableDefenders.Count);
            if (friendlyCityArmies.Count <= reserveCount)
            {
                return new List<Army>();
            }

            // Reserve specific armies across the whole city. A count alone can
            // release a reserved soldier when modules ask about a smaller stack.
            // Mixed/special cities retain the complete legacy ranking, including
            // its soft special preference. Ordinary role selection is deferred there.
            var reserveOrder = reservableDefenders.Any(army => army.IsSpecial())
                ? reservableDefenders.OrderBy(GetMobilityPriority)
                    .ThenByDescending(army => army.Id)
                : reservableDefenders.OrderBy(army => army.Moves)
                    .ThenByDescending(army => army.Strength)
                    .ThenByDescending(army => army.Id);
            foreach (var army in reserveOrder.Where(army => !reserved.Contains(army)).Take(reserveCount - reserved.Count))
            {
                reserved.Add(army);
            }
            return stack
                .Where(army => !reserved.Contains(army))
                .OrderByDescending(GetMobilityPriority)
                .ThenBy(army => army.Id)
                .ToList();
        }

        internal static bool IsHomeCity(City city, Player player)
        {
            return city == player.Capitol || city.Info.ClanName == player.Clan.ShortName;
        }

        internal int GetRoutineDefenderTarget(City city, Player player)
        {
            if (this.minimumOwnedCityDefenders <= 0 || city == null || player == null || city.Player != player)
                return 0;

            var cities = player.CityCount;
            // Opening forces may explore and expand freely. A mature but small
            // or recovering realm still uses the lighter established-city target.
            if (player.Turn <= 8) return 0;
            var target = player.Turn >= 30 && cities >= 6 ? 2 : 1;
            if (player.GetIncome() <= player.GetUpkeep() && player.Gold < System.Math.Max(1, player.GetIncome() * 2))
                target = 1;
            return target;
        }

        private HashSet<Army> GetRoutineReserves(Player player)
        {
            if (this.decisionRoutineReserves != null && this.decisionRoutineReserves.TryGetValue(player, out var cached))
                return cached;

            var ordinary = player.GetArmies()
                .Where(army => !army.IsDead && !(army is Hero) && !army.IsSpecial() &&
                    (army.CanWalk || army.CanFly))
                .ToList();
            // Routine defense must leave at least half the ordinary army free.
            // Actual reachable threats retain their independent emergency reserve.
            var budget = ordinary.Count / 2;
            var enemyCities = Game.Current.Players.Where(other => other != player && !other.IsDead)
                .SelectMany(other => other.GetCities()).Where(city => city?.Tile != null).ToList();
            var cities = player.GetCities().Where(city => city?.Tile != null)
                .Select(city => new
                {
                    City = city,
                    Target = this.GetRoutineDefenderTarget(city, player),
                    Armies = ordinary.Where(army => army.Tile?.City == city)
                        .OrderBy(army => army.Moves).ThenByDescending(army => army.Strength)
                        .ThenByDescending(army => army.Id).ToList(),
                    // This orders scarce routine coverage, never declares a city safe.
                    // Fast-enemy safety still uses legal route costs above.
                    FrontierDistance = enemyCities.Select(enemy => GetManhattanDistance(city.Tile, enemy.Tile))
                        .DefaultIfEmpty(int.MaxValue).Min()
                })
                .Where(entry => entry.Target > 0 && entry.Armies.Count > 0)
                .OrderByDescending(entry => entry.City == player.Capitol)
                .ThenBy(entry => entry.FrontierDistance)
                .ThenByDescending(entry => entry.City.Income)
                .ThenBy(entry => entry.City.ShortName, StringComparer.Ordinal)
                .ToList();
            // An arriving expedition should not pull an existing sentry off
            // another post when the ordinary garrison budget is already full.
            // Count the traveler's remaining watch only until movement refreshes.
            Army consolidating = null;
            if (budget > 0 && cities.Count > budget)
            {
                var outpost = cities.FirstOrDefault(entry => entry.Armies.Count == 1 &&
                    entry.Armies[0].MovesRemaining < entry.Armies[0].Moves &&
                    entry.City.Barracks?.ArmyInTraining == null && !IsHomeCity(entry.City, player));
                consolidating = outpost?.Armies[0];
            }
            var reserved = new HashSet<Army>();
            // Fill light coverage before adding a second defender anywhere.
            for (var rank = 0; rank < 2 && reserved.Count < budget; rank++)
            {
                foreach (var entry in cities)
                {
                    if (rank < entry.Target && rank < entry.Armies.Count && entry.Armies[rank] != consolidating)
                        reserved.Add(entry.Armies[rank]);
                    if (reserved.Count >= budget) break;
                }
            }
            if (consolidating != null) reserved.Add(consolidating);
            if (this.decisionRoutineReserves != null) this.decisionRoutineReserves[player] = reserved;
            return reserved;
        }

        internal bool HasRoomForExpedition(Player player)
        {
            // Do not borrow another guard when an arrival is already covering
            // an extra post outside the normal half-army allowance.
            var ordinary = player.GetArmies().Count(a => !a.IsDead && !(a is Hero) &&
                !a.IsSpecial() && (a.CanWalk || a.CanFly));
            return GetRoutineReserves(player).Count <= ordinary / 2;
        }

        private static int GetProductionReserve(City city)
        {
            // Production throughput matters more than fortification. Mobility is
            // a bounded modifier so fast units do not consume the whole field army.
            var production = city.Barracks?.GetProductionKinds();
            if (production == null || production.Count == 0)
            {
                return 1;
            }

            var throughput = production
                .Where(slot => slot != null && slot.TurnsToProduce > 0 && slot.Strength > 0)
                .Select(slot => (slot.Strength / (double)slot.TurnsToProduce) *
                    System.Math.Max(0.5, System.Math.Min(1.5, slot.Moves / 10.0)))
                .DefaultIfEmpty(0.0)
                .Max();
            return (int)System.Math.Max(1, System.Math.Min(MaximumProductionReserve,
                System.Math.Ceiling(throughput)));
        }

        public bool CanEnemyReachCity(City city, Player player, int turns)
        {
            if (city == null) throw new ArgumentNullException(nameof(city));
            if (player == null) throw new ArgumentNullException(nameof(player));
            if (turns < 1) throw new ArgumentOutOfRangeException(nameof(turns));

            var key = (city, player, turns);
            if (this.decisionThreats != null && this.decisionThreats.TryGetValue(key, out var cached))
            {
                return cached;
            }

            var reachable = CalculateEnemyReachCity(city, player, turns);
            if (this.decisionThreats != null) this.decisionThreats[key] = reachable;
            return reachable;
        }

        private static bool CalculateEnemyReachCity(City city, Player player, int turns)
        {
            var approaches = city.GetTiles()
                .Where(tile => tile != null)
                .SelectMany(entry => entry.GetNineGrid().Cast<Tile>()
                    .Where(tile => tile != null && tile.City != city && entry.IsNeighbor(tile))
                    .Select(tile => new { Tile = tile, EntryCost = entry.Terrain.MovementCost }))
                .GroupBy(approach => approach.Tile)
                .Select(group => new { Tile = group.Key, EntryCost = group.Min(approach => approach.EntryCost) })
                .ToList();

            var reachTrees = new List<KeyValuePair<int, DijkstraPathingStrategy.SourceTree>>();
            foreach (var enemy in Game.Current.Players
                .Where(other => other != player && !other.IsDead)
                .SelectMany(other => other.GetArmies())
                .Where(army => !army.IsDead && army.Tile != null))
            {
                var attacker = new List<Army> { enemy };
                try
                {
                foreach (var approach in approaches)
                {
                    var movesToApproach = enemy.Moves * turns - approach.EntryCost;
                    var distance = System.Math.Max(System.Math.Abs(enemy.Tile.X - approach.Tile.X),
                        System.Math.Abs(enemy.Tile.Y - approach.Tile.Y));
                    if (distance > movesToApproach)
                    {
                        continue;
                    }

                    if (enemy.Tile == approach.Tile)
                    {
                        return true;
                    }

                    if (!approach.Tile.HasRoom(1) || !approach.Tile.CanTraverseHere(attacker))
                    {
                        continue;
                    }

                    if (CanReachApproach(enemy, attacker, approach.Tile, movesToApproach, reachTrees))
                    {
                        return true;
                    }
                }
                }
                finally
                {
                    foreach (var entry in reachTrees) entry.Value.Release();
                    reachTrees.Clear();
                }
            }

            return false;
        }

        private static readonly DijkstraPathingStrategy ReachTreeRouter = new DijkstraPathingStrategy();

        // One resumable search per (enemy, budget): the admission box depends only on those, so each answer
        // equals the independent constrained search that the loop would otherwise repeat per approach.
        private static DijkstraPathingStrategy.SourceTree GetReachTree(IPathingStrategy pathing, Army enemy,
            List<Army> attacker, int budget, List<KeyValuePair<int, DijkstraPathingStrategy.SourceTree>> trees)
        {
            if (trees == null) return null;
            // AStarPathingStrategy forwards every query unchanged to a stateless Dijkstra router.
            DijkstraPathingStrategy dijkstra;
            if (pathing.GetType() == typeof(DijkstraPathingStrategy)) dijkstra = (DijkstraPathingStrategy)pathing;
            else if (pathing.GetType() == typeof(AStarPathingStrategy)) dijkstra = ReachTreeRouter;
            else return null;

            foreach (var entry in trees)
            {
                if (entry.Key == budget) return entry.Value;
            }

            var tree = dijkstra.CreateSourceTree(World.Current.Map, attacker, false, CreateApproachAdmission(enemy, budget));
            if (tree != null) trees.Add(new KeyValuePair<int, DijkstraPathingStrategy.SourceTree>(budget, tree));
            return tree;
        }

        private static Predicate<Tile> CreateApproachAdmission(Army enemy, int budget)
        {
            return CostNeutralTileAdmission.Wrap(tile => tile == enemy.Tile || (tile.HasRoom(1) &&
                Math.Abs(tile.X - enemy.Tile.X) <= budget && Math.Abs(tile.Y - enemy.Tile.Y) <= budget));
        }

        private static bool CanReachApproach(Army enemy, List<Army> attacker, Tile approach, int budget,
            List<KeyValuePair<int, DijkstraPathingStrategy.SourceTree>> trees = null)
        {
            var pathing = Game.Current.PathingStrategy;
            IList<Tile> route;
            var tree = GetReachTree(pathing, enemy, attacker, budget, trees);
            if (tree != null && tree.TryFindRoute(approach, out route, out _))
            {
                // Answered by the shared search.
            }
            else if (pathing is IConstrainedPathingStrategy constrained)
            {
                constrained.FindShortestRoute(World.Current.Map, attacker, approach, out route, out _, false,
                    CreateApproachAdmission(enemy, budget));
            }
            else
            {
                pathing.FindShortestRoute(World.Current.Map, attacker, approach, out route, out _, ignoreClan: false);
            }

            return route != null && route.Count > 0 && route.Skip(1).All(tile => tile.HasRoom(1)) &&
                route.Skip(1).Sum(enemy.GetEffectiveMovementCost) <= budget;
        }

        private static int GetMobilityPriority(Army army)
        {
            var priority = army.Strength + army.MovesRemaining;
            if (army is Hero)
            {
                priority += 100;
            }

            if (army.IsSpecial())
            {
                priority += 25;
            }

            return priority;
        }

        private static int CountNearbyEnemies(Player player, Tile origin)
        {
            if (!Game.IsInitialized() || player == null || origin == null)
            {
                return 0;
            }

            var count = 0;
            foreach (var other in Game.Current.Players)
            {
                if (other == null || other == player || other.IsDead)
                {
                    continue;
                }

                var armies = other.ArmiesView;
                for (var i = 0; i < armies.Count; i++)
                {
                    var army = armies[i];
                    if (army != null &&
                        !army.IsDead &&
                        army.Tile != null &&
                        GetManhattanDistance(origin, army.Tile) <= OwnedCityThreatRadius)
                    {
                        count++;
                    }
                }
            }

            return count;
        }

        private static int GetManhattanDistance(Tile a, Tile b)
        {
            return System.Math.Abs(a.X - b.X) + System.Math.Abs(a.Y - b.Y);
        }
    }
}
