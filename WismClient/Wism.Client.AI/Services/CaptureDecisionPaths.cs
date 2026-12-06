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
        // Lookup-only key; never stored in routes or trees.
        private readonly Query probe = new Query();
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
            if (map == null || armies == null || armies.Count == 0 || ContainsNull(armies))
            {
                Inner.FindShortestRoute(map, armies, target, out fastestRoute, out distance, ignoreClan);
                return;
            }

            // Hits are the common case; probe with a reused key and only copy the stack into an owned key on a miss.
            probe.Reset(map, armies, target, ignoreClan);
            if (!routes.TryGetValue(probe, out var saved))
            {
                IList<Tile> path;
                if (!TryTreeRoute(map, armies, target, ignoreClan, out path, out distance))
                    Inner.FindShortestRoute(map, armies, target, out path, out distance, ignoreClan);
                saved = new Route(path == null ? null : path.ToArray(), distance);
                routes.Add(new Query(map, armies, target, ignoreClan), saved);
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
        // Least-recently-used order is kept by use stamps rather than move-to-front shifting; eviction picks
        // the oldest stamp, which is the entry move-to-front would have left last.
        private readonly List<TreeEntry> trees = new List<TreeEntry>();
        private long treeClock;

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

            TreeEntry entry = null;
            for (var i = 0; i < trees.Count; i++)
            {
                if (!trees[i].Key.Matches(map, armies, null, ignoreClan)) continue;
                entry = trees[i];
                break;
            }

            if (entry == null && !ignoreClan && TryClanRouteFromIgnoreClanTree(map, armies, target, out path, out distance))
                return true;

            var tree = entry?.Tree;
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
                if (entry != null) trees.Remove(entry);
                tree.Release();
                throw;
            }

            if (entry != null)
            {
                entry.LastUse = ++treeClock;
                return true;
            }

            trees.Add(new TreeEntry(new Query(map, armies, null, ignoreClan), tree, ++treeClock));
            if (trees.Count > MaxTrees)
            {
                var oldest = 0;
                for (var i = 1; i < trees.Count; i++)
                    if (trees[i].LastUse < trees[oldest].LastUse) oldest = i;
                trees[oldest].Tree.Release();
                trees.RemoveAt(oldest);
            }
            return true;
        }

        // Clan-respecting queries usually follow an ignore-clan query from the same stack (attack position, then
        // route to it). The ignore-clan tree answers exactly while the clan rule has not yet changed its search.
        private bool TryClanRouteFromIgnoreClanTree(Tile[,] map, List<Army> armies, Tile target,
            out IList<Tile> path, out float distance)
        {
            path = null;
            distance = int.MaxValue;
            for (var i = 0; i < trees.Count; i++)
            {
                var entry = trees[i];
                if (!entry.Key.Matches(map, armies, null, true)) continue;
                try
                {
                    if (!entry.Tree.TryFindClanRoute(target, out path, out distance)) return false;
                }
                catch
                {
                    // The interrupted tree cannot resume exactly; the clan search below keeps this query exact.
                    trees.RemoveAt(i);
                    entry.Tree.Release();
                    path = null;
                    distance = int.MaxValue;
                    return false;
                }

                entry.LastUse = ++treeClock;
                return true;
            }

            return false;
        }

        private static bool ContainsNull(List<Army> armies)
        {
            for (var i = 0; i < armies.Count; i++)
                if (armies[i] == null) return true;
            return false;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            routes.Clear();
            foreach (var entry in trees) entry.Tree.Release();
            trees.Clear();
            var callback = release;
            release = null;
            callback?.Invoke();
        }

        private sealed class TreeEntry
        {
            internal readonly Query Key;
            internal readonly DijkstraPathingStrategy.SourceTree Tree;
            internal long LastUse;
            internal TreeEntry(Query key, DijkstraPathingStrategy.SourceTree tree, long lastUse)
            {
                Key = key;
                Tree = tree;
                LastUse = lastUse;
            }
        }

        private sealed class Route
        {
            internal readonly Tile[] Tiles;
            internal readonly float Distance;
            internal Route(Tile[] tiles, float distance) { Tiles = tiles; Distance = distance; }
        }

        private sealed class Query : IEquatable<Query>
        {
            private Tile[,] map;
            // Owned keys size the array exactly; the probe reuses a larger buffer, so compare by count.
            private Army[] armies;
            private int count;
            private Tile target;
            private bool ignoreClan;
            private int hash;

            internal Query()
            {
                armies = Array.Empty<Army>();
            }

            internal Query(Tile[,] map, List<Army> armies, Tile target, bool ignoreClan)
            {
                this.armies = armies.ToArray();
                Init(map, armies.Count, target, ignoreClan);
            }

            internal void Reset(Tile[,] map, List<Army> armies, Tile target, bool ignoreClan)
            {
                if (this.armies.Length < armies.Count) this.armies = new Army[Math.Max(armies.Count, 8)];
                armies.CopyTo(this.armies);
                Init(map, armies.Count, target, ignoreClan);
            }

            private void Init(Tile[,] map, int count, Tile target, bool ignoreClan)
            {
                this.map = map;
                this.count = count;
                this.target = target;
                this.ignoreClan = ignoreClan;
                unchecked
                {
                    hash = RuntimeHelpers.GetHashCode(map);
                    hash = hash * 31 + (target == null ? 0 : RuntimeHelpers.GetHashCode(target));
                    hash = hash * 31 + (ignoreClan ? 1 : 0);
                    for (var i = 0; i < count; i++) hash = hash * 31 + RuntimeHelpers.GetHashCode(armies[i]);
                }
            }

            public bool Equals(Query other)
            {
                if (other == null || !ReferenceEquals(map, other.map) ||
                    !ReferenceEquals(target, other.target) || ignoreClan != other.ignoreClan ||
                    count != other.count) return false;
                for (var i = 0; i < count; i++)
                    if (!ReferenceEquals(armies[i], other.armies[i])) return false;
                return true;
            }

            // Equals against the key the arguments would build, without building it.
            internal bool Matches(Tile[,] otherMap, List<Army> otherArmies, Tile otherTarget, bool otherIgnoreClan)
            {
                if (!ReferenceEquals(map, otherMap) || !ReferenceEquals(target, otherTarget) ||
                    ignoreClan != otherIgnoreClan || count != otherArmies.Count) return false;
                for (var i = 0; i < count; i++)
                    if (!ReferenceEquals(armies[i], otherArmies[i])) return false;
                return true;
            }
            public override bool Equals(object obj) => obj is Query other && Equals(other);
            public override int GetHashCode() => hash;
        }
    }
}
