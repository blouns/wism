using System;
using System.Collections.Generic;
using Wism.Client.Core;
using Wism.Client.Core.Armies;
using Wism.Client.Core.Armies.MovementStrategies;
using Wism.Client.Core.Armies.TerrainTraversalStrategies;
using Wism.Client.MapObjects;

namespace Wism.Client.Pathing
{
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

            var queue = new PathNodeQueue();
            var visited = new HashSet<PathNode>();

            var graph = new LazyGraph(map, armiesToMove, target, ignoreClan, admitTile);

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
                if (visited.Contains(currentNode) || currentEntry.Distance > currentNode.Distance)
                {
                    continue;
                }

                visited.Add(currentNode);
                diagnostics?.PathExpanded();

                if (currentNode.Value == target)
                {
                    if (currentNode.Previous != null || currentNode.Value == armiesToMove[0].Tile)
                    {
                        // Construct the shortest path and record total distance
                        var totalDistance = currentNode.Distance;
                        var path = new List<Tile>();
                        while (currentNode != null)
                        {
                            path.Insert(0, currentNode.Value);
                            currentNode = currentNode.Previous;
                        }

                        // Return values
                        fastestRoute = path;
                        distance = totalDistance;
                        break;
                    }
                }

                PrepareNeighbors(graph, currentNode);
                foreach (var neighbor in currentNode.Neighbors)
                {
                    UpdateNeighborIfShorter(queue, visited, currentNode, neighbor, armiesToMove, graph);
                }
            }
            }
        }

        private sealed class IndexedPathNode : PathNode
        {
            public int ArrayX { get; set; }
            public int ArrayY { get; set; }
            public int? MovementCost { get; set; }
        }

        private sealed class LazyGraph
        {
            private readonly Tile[,] map;
            private readonly List<Army> armies;
            private readonly Tile target;
            private readonly bool ignoreClan;
            private readonly Predicate<Tile> admitTile;
            private readonly PathNode[,] nodes;
            private readonly bool[,] evaluated;
            private bool memoizeMovementCost;
            public int Width => this.map.GetLength(0);
            public int Height => this.map.GetLength(1);

            public LazyGraph(Tile[,] map, List<Army> armies, Tile target, bool ignoreClan, Predicate<Tile> admitTile)
            {
                this.map = map;
                this.armies = armies;
                this.target = target;
                this.ignoreClan = ignoreClan;
                this.admitTile = admitTile;
                this.nodes = new PathNode[map.GetLength(0), map.GetLength(1)];
                this.evaluated = new bool[map.GetLength(0), map.GetLength(1)];
                this.memoizeMovementCost = admitTile == null && HasBuiltInCosts(armies);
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
                double a = neighbor.Value.X - current.Value.X;
                double b = neighbor.Value.Y - current.Value.Y;
                var euclidean = Convert.ToSingle(Math.Sqrt(a * a + b * b));
                var diagonalBias = euclidean - (float)Math.Floor(euclidean);
                var indexed = (IndexedPathNode)neighbor;
                if (!indexed.MovementCost.HasValue)
                    indexed.MovementCost = PathNode.GetMovementCost(neighbor.Value, armiesToMove);
                return diagonalBias + indexed.MovementCost.Value;
            }

            public PathNode this[int x, int y]
            {
                get
                {
                    if (this.evaluated[x, y]) return this.nodes[x, y];
                    this.evaluated[x, y] = true;
                    var tile = this.map[x, y];
                    // Naval traversal can inspect resident armies' virtual CanFloat property.
                    // Disable before invoking it; no full-world scan or cross-query state.
                    if (this.memoizeMovementCost && tile != null &&
                        (!HasBuiltInArmies(tile.Armies) || !HasBuiltInArmies(tile.VisitingArmies)))
                        this.memoizeMovementCost = false;
                    if (this.admitTile != null && !this.admitTile(tile)) return null;
                    if (!this.ignoreClan &&
                        ((tile.HasArmies() && tile.Armies.Exists(army => army.Clan != this.armies[0].Clan)) ||
                         (tile.HasVisitingArmies() && tile.VisitingArmies.Exists(army => army.Clan != this.armies[0].Clan))))
                        return null;
                    // Leaving an occupied tile is not entering it: passengers may land
                    // after their carrier leaves. Destinations still require traversal.
                    if (tile.CanTraverseHere(this.armies, this.ignoreClan) ||
                        ReferenceEquals(tile, this.armies[0].Tile) ||
                        (this.ignoreClan && x == this.target.X && y == this.target.Y))
                        this.nodes[x, y] = new IndexedPathNode { Distance = int.MaxValue, Value = tile, ArrayX = x, ArrayY = y };
                    return this.nodes[x, y];
                }
            }
        }

        private static void PrepareNeighbors(LazyGraph graph, PathNode node)
        {
            // Preserve the eager implementation's ordering, including edge tie breaks.
            var indexed = (IndexedPathNode)node;
            int x = indexed.ArrayX, y = indexed.ArrayY;
            int mapSizeX = graph.Width, mapSizeY = graph.Height;
            var xMax = mapSizeX - 1;
            var yMax = mapSizeY - 1;
            if (x == 0 && y == 0)
            {
                // Upper-left corner
                graph[x, y].AddNeighbor(graph[x + 1, y]);
                graph[x, y].AddNeighbor(graph[x + 1, y + 1]);
                graph[x, y].AddNeighbor(graph[x, y + 1]);
            }
            else if (x == 0 && y == yMax)
            {
                // Lower-left corner
                graph[x, y].AddNeighbor(graph[x + 1, y]);
                graph[x, y].AddNeighbor(graph[x + 1, y - 1]);
                graph[x, y].AddNeighbor(graph[x, y - 1]);
            }
            else if (x == xMax && y == 0)
            {
                // Upper-right corner
                graph[x, y].AddNeighbor(graph[x - 1, y]);
                graph[x, y].AddNeighbor(graph[x - 1, y + 1]);
                graph[x, y].AddNeighbor(graph[x, y + 1]);
            }
            else if (x == xMax && y == yMax)
            {
                // Lower-right corner
                graph[x, y].AddNeighbor(graph[x - 1, y]);
                graph[x, y].AddNeighbor(graph[x - 1, y - 1]);
                graph[x, y].AddNeighbor(graph[x, y - 1]);
            }
            else if (y == 0)
            {
                // Top middle
                graph[x, y].AddNeighbor(graph[x - 1, y]);
                graph[x, y].AddNeighbor(graph[x - 1, y + 1]);
                graph[x, y].AddNeighbor(graph[x, y + 1]);
                graph[x, y].AddNeighbor(graph[x + 1, y]);
                graph[x, y].AddNeighbor(graph[x + 1, y + 1]);
            }
            else if (y == yMax)
            {
                // Bottom middle
                graph[x, y].AddNeighbor(graph[x - 1, y]);
                graph[x, y].AddNeighbor(graph[x - 1, y - 1]);
                graph[x, y].AddNeighbor(graph[x, y - 1]);
                graph[x, y].AddNeighbor(graph[x + 1, y]);
                graph[x, y].AddNeighbor(graph[x + 1, y - 1]);
            }
            else if (x == 0)
            {
                // Left middle
                graph[x, y].AddNeighbor(graph[x, y - 1]);
                graph[x, y].AddNeighbor(graph[x, y + 1]);
                graph[x, y].AddNeighbor(graph[x + 1, y]);
                graph[x, y].AddNeighbor(graph[x + 1, y - 1]);
                graph[x, y].AddNeighbor(graph[x + 1, y + 1]);
            }
            else if (x == xMax)
            {
                // Right middle
                graph[x, y].AddNeighbor(graph[x, y - 1]);
                graph[x, y].AddNeighbor(graph[x, y + 1]);
                graph[x, y].AddNeighbor(graph[x - 1, y]);
                graph[x, y].AddNeighbor(graph[x - 1, y - 1]);
                graph[x, y].AddNeighbor(graph[x - 1, y + 1]);
            }
            else
            {
                // Middle
                graph[x, y].AddNeighbor(graph[x, y - 1]);
                graph[x, y].AddNeighbor(graph[x, y + 1]);
                graph[x, y].AddNeighbor(graph[x - 1, y]);
                graph[x, y].AddNeighbor(graph[x - 1, y - 1]);
                graph[x, y].AddNeighbor(graph[x - 1, y + 1]);
                graph[x, y].AddNeighbor(graph[x + 1, y]);
                graph[x, y].AddNeighbor(graph[x + 1, y - 1]);
                graph[x, y].AddNeighbor(graph[x + 1, y + 1]);
            }

        }

        private static void UpdateNeighborIfShorter(
            PathNodeQueue queue,
            HashSet<PathNode> visited,
            PathNode currentNode,
            PathNode neighborNode,
            List<Army> armiesToMove,
            LazyGraph graph)
        {
            if (neighborNode == null || visited.Contains(neighborNode))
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

        private sealed class PathNodeQueue
        {
            private readonly List<PathNodeQueueEntry> entries = new List<PathNodeQueueEntry>();

            public int Count => this.entries.Count;

            public void Enqueue(PathNode node, float distance)
            {
                this.entries.Add(new PathNodeQueueEntry(node, distance));
                SiftUp(this.entries.Count - 1);
            }

            public PathNodeQueueEntry Dequeue()
            {
                var result = this.entries[0];
                var lastIndex = this.entries.Count - 1;
                this.entries[0] = this.entries[lastIndex];
                this.entries.RemoveAt(lastIndex);
                if (this.entries.Count > 0)
                {
                    SiftDown(0);
                }

                return result;
            }

            private void SiftUp(int index)
            {
                while (index > 0)
                {
                    var parent = (index - 1) / 2;
                    if (this.entries[parent].Distance <= this.entries[index].Distance)
                    {
                        break;
                    }

                    Swap(parent, index);
                    index = parent;
                }
            }

            private void SiftDown(int index)
            {
                while (true)
                {
                    var left = index * 2 + 1;
                    var right = left + 1;
                    var smallest = index;

                    if (left < this.entries.Count && this.entries[left].Distance < this.entries[smallest].Distance)
                    {
                        smallest = left;
                    }

                    if (right < this.entries.Count && this.entries[right].Distance < this.entries[smallest].Distance)
                    {
                        smallest = right;
                    }

                    if (smallest == index)
                    {
                        break;
                    }

                    Swap(index, smallest);
                    index = smallest;
                }
            }

            private void Swap(int left, int right)
            {
                var temp = this.entries[left];
                this.entries[left] = this.entries[right];
                this.entries[right] = temp;
            }
        }
    }
}
