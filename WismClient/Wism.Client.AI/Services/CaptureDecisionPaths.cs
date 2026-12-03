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
                Inner.FindShortestRoute(map, armies, target, out var path, out distance, ignoreClan);
                saved = new Route(path == null ? null : path.ToArray(), distance);
                routes.Add(query, saved);
            }
            distance = saved.Distance;
            // MoveOnceCommand owns and may mutate its path. Never share the cached list.
            fastestRoute = saved.Tiles == null ? null : new List<Tile>(saved.Tiles);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            routes.Clear();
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
