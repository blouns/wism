using System;
using System.Buffers;
using System.Collections.Generic;
using Wism.Client.Core;
using Wism.Client.Core.Armies;
using Wism.Client.Core.Armies.MovementStrategies;
using Wism.Client.Core.Armies.TerrainTraversalStrategies;
using Wism.Client.MapObjects;

namespace Wism.Client.Pathing
{
    /// <summary>
    ///     Marks an admission predicate that only reads tiles (at most pruning dead armies, which the
    ///     graph already does) and never changes movement costs, so per-tile costs may be memoized.
    /// </summary>
    public static class CostNeutralTileAdmission
    {
        public static Predicate<Tile> Wrap(Predicate<Tile> admit)
        {
            if (admit == null) throw new ArgumentNullException(nameof(admit));
            return new Holder(admit).Admit;
        }

        internal static bool IsCostNeutral(Predicate<Tile> admit) => admit?.Target is Holder;

        private sealed class Holder
        {
            private readonly Predicate<Tile> inner;
            public Holder(Predicate<Tile> inner) => this.inner = inner;
            public bool Admit(Tile tile) => this.inner(tile);
        }
    }

    public class DijkstraPathingStrategy : IConstrainedPathingStrategy
    {
        public void FindShortestRoute(Tile[,] map, List<Army> armiesToMove, Tile target, out IList<Tile> fastestRoute,
            out float distance, bool ignoreClan = false)
        {
            this.FindShortestRoute(map, armiesToMove, target, out fastestRoute, out distance, ignoreClan, null);
        }

        public void FindShortestRoute(Tile[,] map, List<Army> armiesToMove, Tile target, out IList<Tile> fastestRoute,
            out float distance, bool ignoreClan, Predicate<Tile> admitTile)
        {
            var diagnostics = Wism.Client.Diagnostics.PerformanceProbe.Current;
            diagnostics?.PathStarted(map == null ? 0 : map.Length);
            using (Wism.Client.Diagnostics.PerformanceProbe.Measure("pathfinding"))
            {
            if (map == null)
            {
                throw new ArgumentNullException(nameof(map));
            }

            if (armiesToMove == null || armiesToMove.Count == 0)
            {
                throw new ArgumentNullException(nameof(armiesToMove));
            }

            if (map.GetLength(0) == 1 || map.GetLength(1) == 1)
            {
                throw new ArgumentOutOfRangeException("Map bounds must be at least 2x2.");
            }

            fastestRoute = new List<Tile>();
            distance = int.MaxValue;

            var queue = PathNodeQueue.Rent();
            try
            {
            var neighbors = new NeighborBuffer();

            var graph = new LazyGraph(map, armiesToMove, target, ignoreClan, admitTile);
            try
            {

            // Distance from source to source is zero
            var sourceX = armiesToMove[0].X;
            var sourceY = armiesToMove[0].Y;
            if (sourceX < 0 || sourceY < 0 || sourceX >= map.GetLength(0) || sourceY >= map.GetLength(1))
            {
                return;
            }

            var source = graph[sourceX, sourceY];
            if (source == null)
            {
                return;
            }

            source.Distance = 0.0f;
            queue.Enqueue(source, source.Distance);

            while (queue.Count > 0)
            {
                var currentEntry = queue.Dequeue();
                var currentNode = currentEntry.Node;
                if (IsVisited(currentNode) || currentEntry.Distance > currentNode.Distance)
                {
                    continue;
                }

                MarkVisited(currentNode);
                diagnostics?.PathExpanded();

                if (currentNode.Value == target)
                {
                    if (currentNode.Previous != null || currentNode.Value == armiesToMove[0].Tile)
                    {
                        // Construct the shortest path and record total distance
                        var totalDistance = currentNode.Distance;
                        var path = BuildRoute(currentNode);

                        // Return values
                        fastestRoute = path;
                        distance = totalDistance;
                        break;
                    }
                }

                PrepareNeighbors(graph, currentNode, neighbors);
                for (var i = 0; i < neighbors.Count; i++)
                {
                    UpdateNeighborIfShorter(queue, currentNode, neighbors[i], armiesToMove, graph);
                }
            }
            }
            finally
            {
                // The route holds tiles only; no node escapes this search.
                graph.ReturnStorage();
            }
            }
            finally
            {
                PathNodeQueue.Return(queue);
            }
            }
        }

        // Same tiles and order as appending Previous links then List.Reverse, without regrowth.
        private static List<Tile> BuildRoute(PathNode end)
        {
            var length = 0;
            for (var step = end; step != null; step = step.Previous)
            {
                length++;
            }

            var path = new List<Tile>(length);
            for (var step = end; step != null; step = step.Previous)
            {
                path.Add(step.Value);
            }

            path.Reverse();
            return path;
        }

        /// <summary>
        /// Creates a resumable single-source search for one planning window. Returns null when inputs would
        /// make <see cref="FindShortestRoute(Tile[,], List{Army}, Tile, out IList{Tile}, out float, bool)"/> throw.
        /// The caller must not mutate the world or the army list while the tree is in use.
        /// </summary>
        public SourceTree CreateSourceTree(Tile[,] map, List<Army> armiesToMove, bool ignoreClan)
        {
            return this.CreateSourceTree(map, armiesToMove, ignoreClan, null);
        }

        /// <summary>
        /// As <see cref="CreateSourceTree(Tile[,], List{Army}, bool)"/>, but every answer equals the constrained
        /// <see cref="FindShortestRoute(Tile[,], List{Army}, Tile, out IList{Tile}, out float, bool, Predicate{Tile})"/>
        /// with the same <paramref name="admitTile"/>, which must not depend on the target or on evaluation order.
        /// </summary>
        public SourceTree CreateSourceTree(Tile[,] map, List<Army> armiesToMove, bool ignoreClan,
            Predicate<Tile> admitTile)
        {
            if (map == null || armiesToMove == null || armiesToMove.Count == 0 ||
                map.GetLength(0) == 1 || map.GetLength(1) == 1)
            {
                return null;
            }

            foreach (var army in armiesToMove)
            {
                if (army == null) return null;
            }

            return new SourceTree(map, armiesToMove, ignoreClan, admitTile);
        }

        /// <summary>
        /// Continues one Dijkstra process across targets. The graph never depends on the target, so every
        /// answer equals an independent <see cref="FindShortestRoute(Tile[,], List{Army}, Tile, out IList{Tile}, out float, bool)"/>
        /// call: that call performs the same pops in the same order and only stops earlier.
        /// </summary>
        public sealed class SourceTree
        {
            private readonly Tile[,] map;
            private readonly List<Army> armies;
            private readonly bool ignoreClan;
            private readonly Predicate<Tile> admitTile;
            private LazyGraph graph;
            private readonly PathNodeQueue queue = new PathNodeQueue();
            private readonly NeighborBuffer neighbors = new NeighborBuffer();
            private PathNode pendingExpansion;
            private int popCount;
            private bool started;
            private bool released;

            internal SourceTree(Tile[,] map, List<Army> armies, bool ignoreClan, Predicate<Tile> admitTile = null)
            {
                this.map = map;
                this.armies = armies;
                this.ignoreClan = ignoreClan;
                this.admitTile = admitTile;
            }

            /// <summary>
            /// Returns false when the target needs the independent search's target-only node rule; the caller
            /// must then use <see cref="FindShortestRoute(Tile[,], List{Army}, Tile, out IList{Tile}, out float, bool)"/>.
            /// </summary>
            public bool TryFindRoute(Tile target, out IList<Tile> fastestRoute, out float distance)
            {
                fastestRoute = null;
                distance = int.MaxValue;
                // A released tree no longer owns its nodes; the caller's independent search stays exact.
                if (this.released || target == null || !this.IsTargetIndependent(target))
                {
                    return false;
                }

                var diagnostics = Wism.Client.Diagnostics.PerformanceProbe.Current;
                diagnostics?.PathStarted(this.map.Length);
                using (Wism.Client.Diagnostics.PerformanceProbe.Measure("pathfinding"))
                {
                    fastestRoute = new List<Tile>();
                    if (!this.started)
                    {
                        this.started = true;
                        var sourceX = this.armies[0].X;
                        var sourceY = this.armies[0].Y;
                        if (sourceX < 0 || sourceY < 0 || sourceX >= this.map.GetLength(0) || sourceY >= this.map.GetLength(1))
                        {
                            return true;
                        }

                        this.graph = new LazyGraph(this.map, this.armies, null, this.ignoreClan, this.admitTile, targetFree: true);
                        if (this.ignoreClan) this.graph.TrackClanOutcomes();
                        var source = this.graph[sourceX, sourceY];
                        if (source == null)
                        {
                            return true;
                        }

                        source.Distance = 0.0f;
                        this.queue.Enqueue(source, source.Distance);
                    }

                    var settled = this.Advance(target, false, diagnostics);
                    if (settled != null && (settled.Previous != null || settled.Value == this.armies[0].Tile))
                    {
                        fastestRoute = BuildRoute(settled);
                        distance = settled.Distance;
                    }

                    return true;
                }
            }

            /// <summary>
            /// Answers a same-stack query that respects clans (ignoreClan false) from this ignore-clan tree, exactly
            /// as an independent search would, or returns false when the caller must search. Until the first
            /// expansion that evaluates a tile whose node would differ under the clan rule, both searches perform
            /// the same evaluations, relaxations and pops, so a target popped no later than that expansion has the
            /// same route and distance. Tiles evaluated before it are left exactly as the clan search leaves them.
            /// </summary>
            public bool TryFindClanRoute(Tile target, out IList<Tile> fastestRoute, out float distance)
            {
                fastestRoute = null;
                distance = int.MaxValue;
                if (this.released || !this.started || !this.ignoreClan || this.graph == null || target == null ||
                    this.graph.FirstDivergence < 0)
                {
                    return false;
                }

                var diagnostics = Wism.Client.Diagnostics.PerformanceProbe.Current;
                // Counted only when answered; a declined query is counted by the caller's own search.
                var answered = this.TryAdvanceClan(target, diagnostics, out fastestRoute, out distance);
                if (answered) diagnostics?.PathStarted(this.map.Length);
                return answered;
            }

            private bool TryAdvanceClan(Tile target, Wism.Client.Diagnostics.PerformanceProbe diagnostics,
                out IList<Tile> fastestRoute, out float distance)
            {
                fastestRoute = null;
                distance = int.MaxValue;
                using (Wism.Client.Diagnostics.PerformanceProbe.Measure("pathfinding"))
                {
                    var settled = this.Advance(target, true, diagnostics);
                    if (settled != null)
                    {
                        if (((IndexedPathNode)settled).PopIndex > this.graph.FirstDivergence) return false;
                        fastestRoute = new List<Tile>();
                        if (settled.Previous != null || settled.Value == this.armies[0].Tile)
                        {
                            fastestRoute = BuildRoute(settled);
                            distance = settled.Distance;
                        }

                        return true;
                    }

                    // Both searches exhausted the same reachable set without finding the target.
                    if (this.queue.Count == 0 && this.pendingExpansion == null && this.graph.FirstDivergence == int.MaxValue)
                    {
                        fastestRoute = new List<Tile>();
                        return true;
                    }

                    return false;
                }
            }

            // Continues the search until the target is popped. When clanBound, stops as soon as no later pop
            // could precede the first clan divergence.
            private PathNode Advance(Tile target, bool clanBound, Wism.Client.Diagnostics.PerformanceProbe diagnostics)
            {
                var settled = this.FindSettled(target);
                if (settled != null)
                {
                    return settled;
                }

                if (this.pendingExpansion != null)
                {
                    if (clanBound && this.graph.FirstDivergence < this.popCount) return null;
                    this.ExpandNeighbors(this.pendingExpansion);
                    this.pendingExpansion = null;
                }

                while (this.queue.Count > 0)
                {
                    if (clanBound && this.graph.FirstDivergence < this.popCount) return null;
                    var currentEntry = this.queue.Dequeue();
                    var currentNode = currentEntry.Node;
                    if (IsVisited(currentNode) || currentEntry.Distance > currentNode.Distance)
                    {
                        continue;
                    }

                    MarkVisited(currentNode);
                    ((IndexedPathNode)currentNode).PopIndex = this.popCount++;
                    diagnostics?.PathExpanded();
                    if (currentNode.Value == target &&
                        (currentNode.Previous != null || currentNode.Value == this.armies[0].Tile))
                    {
                        // Match the standalone early exit; relax this node only when a later query needs it.
                        this.pendingExpansion = currentNode;
                        return currentNode;
                    }

                    this.ExpandNeighbors(currentNode);
                }

                return null;
            }

            // Returns the pooled queue buffer. Only for a tree that will never be queried again.
            public void Release()
            {
                this.released = true;
                this.queue.Release();
                this.pendingExpansion = null;
                this.graph?.ReturnStorage();
                this.graph = null;
            }

            private void ExpandNeighbors(PathNode currentNode)
            {
                this.graph.CurrentExpansion = ((IndexedPathNode)currentNode).PopIndex;
                PrepareNeighbors(this.graph, currentNode, this.neighbors);
                for (var i = 0; i < this.neighbors.Count; i++)
                {
                    UpdateNeighborIfShorter(this.queue, currentNode, this.neighbors[i], this.armies, this.graph);
                }
            }

            // The independent search adds a node for an untraversable target when ignoring clans.
            // Only targets for which that rule cannot add a node share this target-free graph.
            private bool IsTargetIndependent(Tile target)
            {
                if (!this.ignoreClan)
                {
                    return true;
                }

                var x = target.X;
                var y = target.Y;
                if (x < 0 || y < 0 || x >= this.map.GetLength(0) || y >= this.map.GetLength(1))
                {
                    return true;
                }

                var tile = this.map[x, y];
                return tile != null && (ReferenceEquals(tile, this.armies[0].Tile) || tile.CanTraverseHere(this.armies, true));
            }

            private PathNode FindSettled(Tile target)
            {
                var node = this.graph?.Peek(target.X, target.Y);
                return node != null && node.Value == target && IsVisited(node) ? node : null;
            }
        }

        private sealed class IndexedPathNode : PathNode
        {
            public int ArrayX { get; set; }
            public int ArrayY { get; set; }
            public int? MovementCost { get; set; }
            public bool Visited;
            public int PopIndex;

            // Same state as a newly constructed node for this tile.
            public void Reset(Tile tile, int x, int y)
            {
                this.Value = tile;
                this.Distance = int.MaxValue;
                this.Previous = null;
                this.Neighbors = null;
                this.ArrayX = x;
                this.ArrayY = y;
                this.MovementCost = null;
                this.Visited = false;
            }
        }

        // Map-sized node storage, reused by the next search once its search has finished. A generation
        // stamp replaces clearing: a slot is evaluated only if stamped with the current generation.
        private sealed class GraphStorage
        {
            // Bounds retained memory; a capture planning scope keeps at most 32 source trees.
            private const int MaxSpares = 32;
            [ThreadStatic] private static List<GraphStorage> spares;

            // Sealed element type: storing a node needs no covariant array-store type walk.
            public readonly IndexedPathNode[] Nodes;
            public readonly IndexedPathNode[] Objects;
            public readonly int[] Evaluated;
            public int Generation;

            private GraphStorage(int length)
            {
                this.Nodes = new IndexedPathNode[length];
                this.Objects = new IndexedPathNode[length];
                this.Evaluated = new int[length];
            }

            public static GraphStorage Rent(int length)
            {
                var pool = spares;
                if (pool != null)
                {
                    for (var i = pool.Count - 1; i >= 0; i--)
                    {
                        var spare = pool[i];
                        if (spare.Nodes.Length != length) continue;
                        pool.RemoveAt(i);
                        if (spare.Generation == int.MaxValue)
                        {
                            Array.Clear(spare.Evaluated, 0, length);
                            spare.Generation = 0;
                        }

                        spare.Generation++;
                        return spare;
                    }
                }

                return new GraphStorage(length) { Generation = 1 };
            }

            public static void Return(GraphStorage storage)
            {
                var pool = spares ?? (spares = new List<GraphStorage>());
                // Oldest first, so a new map size displaces storage sized for an earlier one.
                if (pool.Count == MaxSpares) pool.RemoveAt(0);
                pool.Add(storage);
            }
        }

        // Every searched node belongs to one search's LazyGraph, so a flag matches the former per-search set.
        private static bool IsVisited(PathNode node) => ((IndexedPathNode)node).Visited;
        private static void MarkVisited(PathNode node) => ((IndexedPathNode)node).Visited = true;

        // Replaces per-node Neighbors lists; null entries are skipped exactly as AddNeighbor did.
        private sealed class NeighborBuffer
        {
            private readonly IndexedPathNode[] items = new IndexedPathNode[8];
            public int Count { get; private set; }
            public IndexedPathNode this[int index] => this.items[index];
            public void Clear() => this.Count = 0;

            public void Add(IndexedPathNode neighbor)
            {
                if (neighbor != null)
                {
                    this.items[this.Count++] = neighbor;
                }
            }
        }

        private sealed class LazyGraph
        {
            private readonly Tile[,] map;
            private readonly List<Army> armies;
            private readonly Tile target;
            private readonly bool ignoreClan;
            private readonly Predicate<Tile> admitTile;
            // Flattened x-major (index = x * height + y); multi-dimensional indexing is measurably slower here.
            private readonly IndexedPathNode[] nodes;
            private readonly IndexedPathNode[] objects;
            private readonly int[] evaluated;
            private readonly int generation;
            private GraphStorage storage;
            private readonly int width;
            private readonly int height;
            private readonly bool targetFree;
            private bool memoizeMovementCost;
            public int Width => this.width;
            public int Height => this.height;

            public LazyGraph(Tile[,] map, List<Army> armies, Tile target, bool ignoreClan, Predicate<Tile> admitTile,
                bool targetFree = false)
            {
                this.map = map;
                this.armies = armies;
                this.target = target;
                this.ignoreClan = ignoreClan;
                this.admitTile = admitTile;
                this.targetFree = targetFree;
                this.width = map.GetLength(0);
                this.height = map.GetLength(1);
                this.storage = GraphStorage.Rent(this.width * this.height);
                this.nodes = this.storage.Nodes;
                this.objects = this.storage.Objects;
                this.evaluated = this.storage.Evaluated;
                this.generation = this.storage.Generation;
                this.memoizeMovementCost = (admitTile == null || CostNeutralTileAdmission.IsCostNeutral(admitTile)) &&
                    HasBuiltInCosts(armies);
                this.cacheOpenTileTraversal = HasBuiltInTraversal(Game.CurrentOrNull) && HasBuiltInArmies(armies);
            }

            // With the built-in traversal rules, entering a tile with no city and no resident armies depends only on
            // the fixed stack and the terrain info: the standard rule reads the city and terrain flags, hero flight
            // reads the stack, and the naval rule reads terrain flags and (null) residents without pruning anything.
            private readonly bool cacheOpenTileTraversal;
            private const int MaxOpenTerrains = 32;
            private Wism.Client.Modules.Infos.TerrainInfo[] openTerrains;
            private bool[] openTerrainResults;
            private int openTerrainCount;

            // A moving group can always leave its origin. Elsewhere TryMove
            // counts both stationed and visiting units before it admits the group.
            private bool WouldOverflow(Tile tile)
            {
                return !ReferenceEquals(tile, this.armies[0].Tile) &&
                    (tile.Armies != null || tile.VisitingArmies != null) &&
                    !tile.HasRoom(this.armies.Count);
            }

            private bool CanTraverseTile(Tile tile)
            {
                if (!this.cacheOpenTileTraversal || tile.City != null || tile.Armies != null || tile.Terrain == null)
                    return tile.CanTraverseHere(this.armies, this.ignoreClan);

                var info = tile.Terrain.Info;
                for (var i = 0; i < this.openTerrainCount; i++)
                    if (ReferenceEquals(this.openTerrains[i], info)) return this.openTerrainResults[i];

                var result = tile.CanTraverseHere(this.armies, this.ignoreClan);
                // Terrain infos are shared per kind; a bounded table keeps the scan short even if they are not.
                if (this.openTerrainCount == MaxOpenTerrains) return result;
                if (this.openTerrains == null)
                {
                    this.openTerrains = new Wism.Client.Modules.Infos.TerrainInfo[MaxOpenTerrains];
                    this.openTerrainResults = new bool[MaxOpenTerrains];
                }

                this.openTerrains[this.openTerrainCount] = info;
                this.openTerrainResults[this.openTerrainCount++] = result;
                return result;
            }

            private static bool HasBuiltInTraversal(Game game)
            {
                var traversal = game?.TraversalStrategy as CompositeTraversalStrategy;
                if (traversal == null || traversal.GetType() != typeof(CompositeTraversalStrategy)) return false;
                var traversals = traversal.Strategies;
                return traversals != null && traversals.Count == 3 &&
                    traversals[0]?.GetType() == typeof(StandardTraversalStrategy) &&
                    traversals[1]?.GetType() == typeof(HeroFlightTraversalStrategy) &&
                    traversals[2]?.GetType() == typeof(NavalTraversalStrategy);
            }

            // Custom callbacks may change costs mid-search. Never memoize those routes.
            private static bool HasBuiltInCosts(List<Army> armies)
            {
                var game = Game.CurrentOrNull;
                var movement = game?.MovementCoordinator;
                if (movement == null || movement.GetType() != typeof(MovementStrategyCoordinator)) return false;
                var strategies = movement.Strategies;
                if (strategies.Count != 3 ||
                    strategies[0]?.GetType() != typeof(NavalMovementStrategy) ||
                    strategies[1]?.GetType() != typeof(HeroFlightMovementStrategy) ||
                    strategies[2]?.GetType() != typeof(StandardMovementStrategy)) return false;

                var traversal = game.TraversalStrategy as CompositeTraversalStrategy;
                if (traversal == null || traversal.GetType() != typeof(CompositeTraversalStrategy)) return false;
                var traversals = traversal.Strategies;
                if (traversals == null || traversals.Count != 3 ||
                    traversals[0]?.GetType() != typeof(StandardTraversalStrategy) ||
                    traversals[1]?.GetType() != typeof(HeroFlightTraversalStrategy) ||
                    traversals[2]?.GetType() != typeof(NavalTraversalStrategy)) return false;
                return HasBuiltInArmies(armies);
            }

            private static bool HasBuiltInArmies(List<Army> armies)
            {
                if (armies == null) return true;
                foreach (var army in armies)
                    if (army == null || (army.GetType() != typeof(Army) && army.GetType() != typeof(Hero)))
                        return false;
                return true;
            }

            public float GetDistance(PathNode current, PathNode neighbor, List<Army> armiesToMove)
            {
                if (!this.memoizeMovementCost) return current.GetDistanceTo(neighbor, armiesToMove);

                // Keep PathNode's float conversion, fractional diagonal bias and addition order.
                var dx = neighbor.Value.X - current.Value.X;
                var dy = neighbor.Value.Y - current.Value.Y;
                var diagonalBias = dx >= -1 && dx <= 1 && dy >= -1 && dy <= 1
                    ? (dx != 0 && dy != 0 ? UnitDiagonalBias : 0f)
                    : ComputeDiagonalBias(dx, dy);
                var indexed = (IndexedPathNode)neighbor;
                if (!indexed.MovementCost.HasValue)
                    indexed.MovementCost = this.GetTileMovementCost(neighbor.Value, armiesToMove);
                return diagonalBias + indexed.MovementCost.Value;
            }

            // With the built-in rules, a fixed stack's cost to enter a tile depends only on the terrain's
            // info and movement cost and on whether the tile has a city, except for the Navy coastal-water rule.
            private TerrainCostEntry[] terrainCosts;
            private int terrainCostCount;
            private int navyInStack = -1;

            private int GetTileMovementCost(Tile tile, List<Army> armiesToMove)
            {
                var terrain = tile.Terrain;
                if (!ReferenceEquals(armiesToMove, this.armies) || terrain == null || this.IsNavyWater(terrain))
                    return PathNode.GetMovementCost(tile, armiesToMove);

                var info = terrain.Info;
                var terrainCost = terrain.MovementCost;
                var hasCity = tile.HasCity();
                for (var i = 0; i < this.terrainCostCount; i++)
                {
                    var entry = this.terrainCosts[i];
                    if (ReferenceEquals(entry.Info, info) && entry.TerrainCost == terrainCost && entry.HasCity == hasCity)
                        return entry.Cost;
                }

                var cost = PathNode.GetMovementCost(tile, armiesToMove);
                // Sized for every built-in terrain with and without a city, so it rarely grows.
                if (this.terrainCosts == null) this.terrainCosts = new TerrainCostEntry[32];
                else if (this.terrainCostCount == this.terrainCosts.Length)
                    Array.Resize(ref this.terrainCosts, this.terrainCostCount * 2);
                this.terrainCosts[this.terrainCostCount++] = new TerrainCostEntry(info, terrainCost, hasCity, cost);
                return cost;
            }

            private bool IsNavyWater(Terrain terrain)
            {
                if (this.navyInStack < 0)
                {
                    this.navyInStack = 0;
                    foreach (var army in this.armies)
                        if (army.ShortName == "Navy") this.navyInStack = 1;
                }

                return this.navyInStack == 1 && terrain.ShortName == "Water";
            }

            private struct TerrainCostEntry
            {
                public readonly Wism.Client.Modules.Infos.TerrainInfo Info;
                public readonly int TerrainCost;
                public readonly bool HasCity;
                public readonly int Cost;

                public TerrainCostEntry(Wism.Client.Modules.Infos.TerrainInfo info, int terrainCost, bool hasCity, int cost)
                {
                    this.Info = info;
                    this.TerrainCost = terrainCost;
                    this.HasCity = hasCity;
                    this.Cost = cost;
                }
            }

            private static readonly float UnitDiagonalBias = ComputeDiagonalBias(1, 1);

            private static float ComputeDiagonalBias(double a, double b)
            {
                var euclidean = Convert.ToSingle(Math.Sqrt(a * a + b * b));
                return euclidean - (float)Math.Floor(euclidean);
            }

            // Only when no node of this graph will be read again.
            public void ReturnStorage()
            {
                var owned = this.storage;
                this.storage = null;
                if (owned != null) GraphStorage.Return(owned);
            }

            // Reads an already evaluated node without evaluating it; evaluation order affects memoization.
            public PathNode Peek(int x, int y)
            {
                if (x < 0 || y < 0 || x >= this.Width || y >= this.Height || this.evaluated[x * this.height + y] != this.generation) return null;
                return this.nodes[x * this.height + y];
            }

            public IndexedPathNode this[int x, int y]
            {
                get
                {
                    var index = x * this.height + y;
                    if (this.evaluated[index] == this.generation) return this.nodes[index];
                    this.evaluated[index] = this.generation;
                    // Pooled slots may hold an earlier search's node.
                    this.nodes[index] = null;
                    var tile = this.map[x, y];
                    // Naval traversal can inspect resident armies' virtual CanFloat property.
                    // Disable before invoking it; no full-world scan or cross-query state.
                    if (this.memoizeMovementCost && tile != null &&
                        (!HasBuiltInArmies(tile.Armies) || !HasBuiltInArmies(tile.VisitingArmies)))
                        this.memoizeMovementCost = false;
                    if (this.admitTile != null && !this.admitTile(tile)) return null;
                    // Before this search's own traversal check, which may prune residents.
                    var clanOutcome = this.trackClan ? this.ClanOutcome(tile) : ClanSame;
                    if (!this.ignoreClan &&
                        (this.WouldOverflow(tile) ||
                         (tile.HasArmies() && HasOtherClan(tile.Armies, this.armies[0].Clan)) ||
                         (tile.HasVisitingArmies() && HasOtherClan(tile.VisitingArmies, this.armies[0].Clan))))
                        return null;
                    // Leaving an occupied tile is not entering it: passengers may land
                    // after their carrier leaves. Destinations still require traversal.
                    if (this.CanTraverseTile(tile) ||
                        ReferenceEquals(tile, this.armies[0].Tile) ||
                        (this.ignoreClan && !this.targetFree && x == this.target.X && y == this.target.Y))
                    {
                        var node = this.objects[index] ?? (this.objects[index] = new IndexedPathNode());
                        node.Reset(tile, x, y);
                        this.nodes[index] = node;
                    }

                    if (clanOutcome != ClanSame &&
                        (clanOutcome == ClanDivergent || (clanOutcome == ClanNode) != (this.nodes[index] != null)))
                    {
                        this.FirstDivergence = this.CurrentExpansion;
                        this.trackClan = false;
                    }

                    return this.nodes[index];
                }
            }

            // Clan-outcome tracking for an ignore-clan source tree (see SourceTree.TryFindClanRoute).
            // CurrentExpansion is the pop index whose relaxation evaluates tiles; -1 for the source.
            private const int ClanSame = 0, ClanNode = 1, ClanNoNode = 2, ClanDivergent = 3;
            private bool trackClan;
            public int CurrentExpansion = -1;
            public int FirstDivergence = int.MaxValue;

            // Only the built-in traversal rules, with no admission rule, are known to depend on clans solely
            // through cities and resident armies.
            public void TrackClanOutcomes()
            {
                if (this.ignoreClan && this.admitTile == null && this.cacheOpenTileTraversal) this.trackClan = true;
                else this.FirstDivergence = -1;
            }

            // The node a clan-respecting search would create for this tile, without changing the tile.
            private int ClanOutcome(Tile tile)
            {
                if (tile == null) return ClanDivergent;
                // No city and no residents: the built-in rules ignore the clan flag and nothing is excluded.
                if (tile.City == null && tile.Armies == null && tile.VisitingArmies == null) return ClanSame;
                // Pruning would change these lists; custom armies may run code. Let the clan search do it.
                if (!HasPlainResidents(tile.Armies) || !HasPlainResidents(tile.VisitingArmies)) return ClanDivergent;
                try
                {
                    var clan = this.armies[0].Clan;
                    if (this.WouldOverflow(tile) ||
                        (tile.Armies != null && HasOtherClan(tile.Armies, clan)) ||
                        (tile.VisitingArmies != null && HasOtherClan(tile.VisitingArmies, clan)))
                        return ClanNoNode;
                    return tile.CanTraverseHere(this.armies, false) || ReferenceEquals(tile, this.armies[0].Tile)
                        ? ClanNode
                        : ClanNoNode;
                }
                catch
                {
                    return ClanDivergent;
                }
            }

            // Non-empty, with only live built-in armies: HasArmies would not modify it.
            private static bool HasPlainResidents(List<Army> occupants)
            {
                if (occupants == null) return true;
                if (occupants.Count == 0) return false;
                for (var i = 0; i < occupants.Count; i++)
                {
                    var army = occupants[i];
                    if (army == null || army.IsDead || (army.GetType() != typeof(Army) && army.GetType() != typeof(Hero)))
                        return false;
                }

                return true;
            }

            // Same order and predicate as List.Exists, without a closure allocation per evaluated tile.
            private static bool HasOtherClan(List<Army> occupants, Clan clan)
            {
                for (var i = 0; i < occupants.Count; i++)
                    if (occupants[i].Clan != clan) return true;
                return false;
            }
        }

        private static void PrepareNeighbors(LazyGraph graph, PathNode node, NeighborBuffer neighbors)
        {
            // Preserve the eager implementation's ordering, including edge tie breaks.
            neighbors.Clear();
            var indexed = (IndexedPathNode)node;
            int x = indexed.ArrayX, y = indexed.ArrayY;
            int mapSizeX = graph.Width, mapSizeY = graph.Height;
            var xMax = mapSizeX - 1;
            var yMax = mapSizeY - 1;
            if (x == 0 && y == 0)
            {
                // Upper-left corner
                neighbors.Add(graph[x + 1, y]);
                neighbors.Add(graph[x + 1, y + 1]);
                neighbors.Add(graph[x, y + 1]);
            }
            else if (x == 0 && y == yMax)
            {
                // Lower-left corner
                neighbors.Add(graph[x + 1, y]);
                neighbors.Add(graph[x + 1, y - 1]);
                neighbors.Add(graph[x, y - 1]);
            }
            else if (x == xMax && y == 0)
            {
                // Upper-right corner
                neighbors.Add(graph[x - 1, y]);
                neighbors.Add(graph[x - 1, y + 1]);
                neighbors.Add(graph[x, y + 1]);
            }
            else if (x == xMax && y == yMax)
            {
                // Lower-right corner
                neighbors.Add(graph[x - 1, y]);
                neighbors.Add(graph[x - 1, y - 1]);
                neighbors.Add(graph[x, y - 1]);
            }
            else if (y == 0)
            {
                // Top middle
                neighbors.Add(graph[x - 1, y]);
                neighbors.Add(graph[x - 1, y + 1]);
                neighbors.Add(graph[x, y + 1]);
                neighbors.Add(graph[x + 1, y]);
                neighbors.Add(graph[x + 1, y + 1]);
            }
            else if (y == yMax)
            {
                // Bottom middle
                neighbors.Add(graph[x - 1, y]);
                neighbors.Add(graph[x - 1, y - 1]);
                neighbors.Add(graph[x, y - 1]);
                neighbors.Add(graph[x + 1, y]);
                neighbors.Add(graph[x + 1, y - 1]);
            }
            else if (x == 0)
            {
                // Left middle
                neighbors.Add(graph[x, y - 1]);
                neighbors.Add(graph[x, y + 1]);
                neighbors.Add(graph[x + 1, y]);
                neighbors.Add(graph[x + 1, y - 1]);
                neighbors.Add(graph[x + 1, y + 1]);
            }
            else if (x == xMax)
            {
                // Right middle
                neighbors.Add(graph[x, y - 1]);
                neighbors.Add(graph[x, y + 1]);
                neighbors.Add(graph[x - 1, y]);
                neighbors.Add(graph[x - 1, y - 1]);
                neighbors.Add(graph[x - 1, y + 1]);
            }
            else
            {
                // Middle
                neighbors.Add(graph[x, y - 1]);
                neighbors.Add(graph[x, y + 1]);
                neighbors.Add(graph[x - 1, y]);
                neighbors.Add(graph[x - 1, y - 1]);
                neighbors.Add(graph[x - 1, y + 1]);
                neighbors.Add(graph[x + 1, y]);
                neighbors.Add(graph[x + 1, y - 1]);
                neighbors.Add(graph[x + 1, y + 1]);
            }

        }

        private static void UpdateNeighborIfShorter(
            PathNodeQueue queue,
            PathNode currentNode,
            PathNode neighborNode,
            List<Army> armiesToMove,
            LazyGraph graph)
        {
            if (neighborNode == null || IsVisited(neighborNode))
            {
                return;
            }

            var altDistance = currentNode.Distance + graph.GetDistance(currentNode, neighborNode, armiesToMove);
            if (altDistance < neighborNode.Distance)
            {
                neighborNode.Distance = altDistance;
                neighborNode.Previous = currentNode;
                queue.Enqueue(neighborNode, altDistance);
            }
        }

        private readonly struct PathNodeQueueEntry
        {
            public PathNodeQueueEntry(PathNode node, float distance)
            {
                Node = node;
                Distance = distance;
            }

            public PathNode Node { get; }
            public float Distance { get; }
        }

        // Binary heap over a pooled array. Hole-based sifts make exactly the comparisons of the former
        // swap-based List implementation, so every pop order (including ties) is unchanged.
        private sealed class PathNodeQueue
        {
            private const int MaxRetainedCapacity = 1 << 16;
            private const int InitialCapacity = 64;

            [ThreadStatic] private static PathNodeQueue spare;

            // Largest buffer a released queue needed, capped below the large-object heap. A fresh source tree
            // rents this size once instead of growing through every power of two; heap order is unaffected.
            private const int MaxCapacityHint = 4096;
            [ThreadStatic] private static int capacityHint;

            private PathNodeQueueEntry[] entries = Array.Empty<PathNodeQueueEntry>();
            private int count;

            public int Count => this.count;

            // Reuses one per-thread buffer for standalone searches; nested searches get a fresh queue.
            public static PathNodeQueue Rent()
            {
                var queue = spare ?? new PathNodeQueue();
                spare = null;
                return queue;
            }

            public static void Return(PathNodeQueue queue)
            {
                queue.Clear();
                if (queue.entries.Length <= MaxRetainedCapacity)
                {
                    spare = queue;
                }
                else
                {
                    queue.Release();
                }
            }

            // Returns the buffer to the shared pool; the queue stays usable and starts empty.
            public void Release()
            {
                this.Clear();
                if (this.entries.Length > 0)
                {
                    ArrayPool<PathNodeQueueEntry>.Shared.Return(this.entries);
                    this.entries = Array.Empty<PathNodeQueueEntry>();
                }
            }

            private void Clear()
            {
                Array.Clear(this.entries, 0, this.count);
                this.count = 0;
            }

            private void Grow()
            {
                var old = this.entries;
                var size = old.Length == 0 ? Math.Max(InitialCapacity, capacityHint) : old.Length * 2;
                var grown = ArrayPool<PathNodeQueueEntry>.Shared.Rent(size);
                Array.Copy(old, grown, this.count);
                if (old.Length > 0)
                {
                    Array.Clear(old, 0, this.count);
                    ArrayPool<PathNodeQueueEntry>.Shared.Return(old);
                }

                this.entries = grown;
                if (grown.Length > capacityHint)
                {
                    capacityHint = Math.Min(grown.Length, MaxCapacityHint);
                }
            }

            public void Enqueue(PathNode node, float distance)
            {
                if (this.count == this.entries.Length)
                {
                    this.Grow();
                }

                var items = this.entries;
                var index = this.count++;
                while (index > 0)
                {
                    var parent = (index - 1) / 2;
                    if (items[parent].Distance <= distance)
                    {
                        break;
                    }

                    items[index] = items[parent];
                    index = parent;
                }

                items[index] = new PathNodeQueueEntry(node, distance);
            }

            public PathNodeQueueEntry Dequeue()
            {
                var items = this.entries;
                var result = items[0];
                var lastIndex = --this.count;
                var moving = items[lastIndex];
                items[lastIndex] = default;
                if (lastIndex > 0)
                {
                    var movingDistance = moving.Distance;
                    var index = 0;
                    while (true)
                    {
                        var left = index * 2 + 1;
                        var right = left + 1;
                        var smallest = index;
                        var smallestDistance = movingDistance;

                        if (left < lastIndex && items[left].Distance < smallestDistance)
                        {
                            smallest = left;
                            smallestDistance = items[left].Distance;
                        }

                        if (right < lastIndex && items[right].Distance < smallestDistance)
                        {
                            smallest = right;
                        }

                        if (smallest == index)
                        {
                            break;
                        }

                        items[index] = items[smallest];
                        index = smallest;
                    }

                    items[index] = moving;
                }

                return result;
            }
        }
    }
}
