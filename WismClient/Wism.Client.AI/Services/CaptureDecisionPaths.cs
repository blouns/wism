using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Pathing;

namespace Wism.Client.AI.Services
{
    // Valid only during one synchronous planning call, before any command executes.
    // A separate instance belongs to each CaptureModule; this never replaces global pathing.
    internal sealed class CaptureDecisionPaths : IPathingStrategy, IDisposable
    {
        private readonly Dictionary<Query, Route> routes = new Dictionary<Query, Route>();
        private Action release;
        private bool disposed;
        internal IPathingStrategy Inner { get; }

        internal CaptureDecisionPaths(IPathingStrategy inner, Action release)
        {
            Inner = inner ?? throw new ArgumentNullException(nameof(inner));
            this.release = release;
        }

        public void FindShortestRoute(Tile[,] map, List<Army> armies, Tile target,
            out IList<Tile> fastestRoute, out float distance, bool ignoreClan = false)
        {
            if (disposed) throw new ObjectDisposedException(nameof(CaptureDecisionPaths));
            // Preserve the underlying strategy's validation and exception behavior.
            if (map == null || armies == null || armies.Count == 0 || armies.Any(a => a == null))
            {
                Inner.FindShortestRoute(map, armies, target, out fastestRoute, out distance, ignoreClan);
                return;
            }

            var query = new Query(map, armies, target, ignoreClan);
            if (!routes.TryGetValue(query, out var saved))
            {
                IList<Tile> path;
                if (!TryTreeRoute(map, armies, target, ignoreClan, out path, out distance))
                    Inner.FindShortestRoute(map, armies, target, out path, out distance, ignoreClan);
                saved = new Route(path == null ? null : path.ToArray(), distance);
                routes.Add(query, saved);
            }
            distance = saved.Distance;
            // MoveOnceCommand owns and may mutate its path. Never share the cached list.
            fastestRoute = saved.Tiles == null ? null : new List<Tile>(saved.Tiles);
        }

        // Same source stack, same clan rule: continue one search instead of restarting it per target.
        // Bounded because each tree holds map-sized arrays; eviction only costs a fresh search.
        // Planning revisits every stack (bids, then commands), so the bound must exceed a turn's stack count:
        // an LRU smaller than a cyclic pass evicts every tree before its reuse.
        private const int MaxTrees = 32;
        private readonly DijkstraPathingStrategy treeRouter = new DijkstraPathingStrategy();
        private readonly List<KeyValuePair<Query, DijkstraPathingStrategy.SourceTree>> trees =
            new List<KeyValuePair<Query, DijkstraPathingStrategy.SourceTree>>();

        private bool TryTreeRoute(Tile[,] map, List<Army> armies, Tile target, bool ignoreClan,
            out IList<Tile> path, out float distance)
        {
            path = null;
            distance = int.MaxValue;
            if (target == null) return false;
            // AStarPathingStrategy forwards every query unchanged to a stateless Dijkstra router.
            DijkstraPathingStrategy dijkstra;
            if (Inner.GetType() == typeof(DijkstraPathingStrategy)) dijkstra = (DijkstraPathingStrategy)Inner;
            else if (Inner.GetType() == typeof(AStarPathingStrategy)) dijkstra = treeRouter;
            else return false;

            var key = new Query(map, armies, null, ignoreClan);
            DijkstraPathingStrategy.SourceTree tree = null;
            var treeIndex = -1;
            for (var i = 0; i < trees.Count; i++)
            {
                if (!trees[i].Key.Equals(key)) continue;
                tree = trees[i].Value;
                treeIndex = i;
                break;
            }

            if (tree == null)
            {
                // Copy: the tree outlives this call, and callers may reuse their list.
                tree = dijkstra.CreateSourceTree(map, new List<Army>(armies), ignoreClan);
                if (tree == null) return false;
            }

            try
            {
                if (!tree.TryFindRoute(target, out path, out distance)) return false;
            }
            catch
            {
                // A search interrupted mid-relaxation cannot be resumed exactly.
                if (treeIndex >= 0) trees.RemoveAt(treeIndex);
                tree.Release();
                throw;
            }

            if (treeIndex != 0)
            {
                if (treeIndex > 0) trees.RemoveAt(treeIndex);
                trees.Insert(0, new KeyValuePair<Query, DijkstraPathingStrategy.SourceTree>(key, tree));
                if (trees.Count > MaxTrees)
                {
                    trees[trees.Count - 1].Value.Release();
                    trees.RemoveAt(trees.Count - 1);
                }
            }
            return true;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            routes.Clear();
            foreach (var entry in trees) entry.Value.Release();
            trees.Clear();
            var callback = release;
            release = null;
            callback?.Invoke();
        }

        private sealed class Route
        {
            internal readonly Tile[] Tiles;
            internal readonly float Distance;
            internal Route(Tile[] tiles, float distance) { Tiles = tiles; Distance = distance; }
        }

        private sealed class Query : IEquatable<Query>
        {
            private readonly Tile[,] map;
            private readonly Army[] armies;
            private readonly Tile target;
            private readonly bool ignoreClan;
            private readonly int hash;

            internal Query(Tile[,] map, List<Army> armies, Tile target, bool ignoreClan)
            {
                this.map = map;
                this.armies = armies.ToArray();
                this.target = target;
                this.ignoreClan = ignoreClan;
                unchecked
                {
                    hash = RuntimeHelpers.GetHashCode(map);
                    hash = hash * 31 + (target == null ? 0 : RuntimeHelpers.GetHashCode(target));
                    hash = hash * 31 + (ignoreClan ? 1 : 0);
                    foreach (var army in this.armies) hash = hash * 31 + RuntimeHelpers.GetHashCode(army);
                }
            }

            public bool Equals(Query other)
            {
                if (other == null || !ReferenceEquals(map, other.map) ||
                    !ReferenceEquals(target, other.target) || ignoreClan != other.ignoreClan ||
                    armies.Length != other.armies.Length) return false;
                for (var i = 0; i < armies.Length; i++)
                    if (!ReferenceEquals(armies[i], other.armies[i])) return false;
                return true;
            }
            public override bool Equals(object obj) => obj is Query other && Equals(other);
            public override int GetHashCode() => hash;
        }
    }
}
