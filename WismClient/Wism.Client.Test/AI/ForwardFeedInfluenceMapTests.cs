using System.Collections.Generic;
using NUnit.Framework;
using Wism.Client.AI.InfluenceMaps;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules.Infos;

namespace Wism.Client.Test.AI
{
    /// <summary>
    ///     Prototype acceptance probes for the forward-feed influence map (Recommendation 1).
    ///     These build hand-crafted <see cref="Tile"/> grids and explicit sources, so the flood is
    ///     exercised without initializing a full <see cref="Game"/>.
    /// </summary>
    [TestFixture]
    public class ForwardFeedInfluenceMapTests
    {
        private const double Weak = 4.0;     // a lone scout
        private const double Strong = 72.0;  // a max stack (MaxStrength * MaxArmies)

        private static readonly InfluenceSource[] NoSources = new InfluenceSource[0];

        [Test]
        public void Influence_ReachesFartherAlongRoads_ThanRoughTerrain()
        {
            var roadMap = FillMap(7, 3, MakeTerrain("road", movement: 1, walk: true));
            var roughMap = FillMap(7, 3, MakeTerrain("rough", movement: 4, walk: true));

            var roadField = new ForwardFeedInfluenceMap();
            roadField.Compute(roadMap, new[] { Land(0, 1, Strong) }, NoSources);

            var roughField = new ForwardFeedInfluenceMap();
            roughField.Compute(roughMap, new[] { Land(0, 1, Strong) }, NoSources);

            // Same tile distance, but the road carries influence much farther than rough terrain.
            Assert.That(roadField.GetRawFriendly(roadMap[6, 1]), Is.GreaterThan(0.0));
            Assert.That(roadField.GetRawFriendly(roadMap[6, 1]),
                Is.GreaterThan(roughField.GetRawFriendly(roughMap[6, 1])));
        }

        [Test]
        public void Influence_DoesNotBleedThroughImpassableTerrain()
        {
            // Full-height mountain wall at x = 2 separates the left half from the right half.
            var map = FillMap(5, 3, MakeTerrain("road", movement: 1, walk: true));
            var mountain = MakeTerrain("mountain", movement: 99, walk: false, fly: true);
            for (var y = 0; y < 3; y++)
            {
                map[2, y].Terrain = mountain;
            }

            var field = new ForwardFeedInfluenceMap();
            field.Compute(map, new[] { Land(0, 1, Strong) }, NoSources);

            Assert.That(field.GetRawFriendly(map[1, 1]), Is.GreaterThan(0.0), "near side reachable");
            Assert.That(field.GetRawFriendly(map[3, 1]), Is.EqualTo(0.0), "wall blocks the flood");
            Assert.That(field.GetRawFriendly(map[4, 1]), Is.EqualTo(0.0), "far side unreachable by land");
        }

        [Test]
        public void Influence_RespectsMovementMode_WaterLandSplit()
        {
            // Coast allows walk + float; a deep-water column at x = 2 allows float only.
            var coast = MakeTerrain("coast", movement: 1, walk: true, float_: true);
            var deepWater = MakeTerrain("water", movement: 1, walk: false, float_: true);

            var landMap = FillMap(5, 3, coast);
            var navalMap = FillMap(5, 3, coast);
            for (var y = 0; y < 3; y++)
            {
                landMap[2, y].Terrain = deepWater;
                navalMap[2, y].Terrain = deepWater;
            }

            var landField = new ForwardFeedInfluenceMap();
            landField.Compute(landMap, new[] { Source(0, 1, Strong, walk: true) }, NoSources);

            var navalField = new ForwardFeedInfluenceMap();
            navalField.Compute(navalMap, new[] { Source(0, 1, Strong, float_: true) }, NoSources);

            // Land influence cannot cross the deep water; naval influence can.
            Assert.That(landField.GetRawFriendly(landMap[4, 1]), Is.EqualTo(0.0), "land blocked by water");
            Assert.That(navalField.GetRawFriendly(navalMap[4, 1]), Is.GreaterThan(0.0), "naval crosses water");
        }

        [Test]
        public void Calibration_PreservesMagnitude_ScoutIsNotAnArmy()
        {
            var map = FillMap(5, 3, MakeTerrain("grass", movement: 1, walk: true));

            var weakField = new ForwardFeedInfluenceMap();
            weakField.Compute(map, new[] { Land(2, 1, Weak) }, NoSources);

            var strongField = new ForwardFeedInfluenceMap();
            strongField.Compute(map, new[] { Land(2, 1, Strong) }, NoSources);

            var scout = weakField.GetFriendly(map[2, 1]);
            var army = strongField.GetFriendly(map[2, 1]);

            Assert.That(scout, Is.LessThan(army), "a scout must not calibrate up to an army");
            Assert.That(scout, Is.LessThan(0.2));
            Assert.That(army, Is.EqualTo(1.0).Within(1e-9), "a max stack saturates the calibrated channel");
        }

        [Test]
        public void Tension_MarksFrontLine_BetweenOpposingSources()
        {
            var map = FillMap(5, 3, MakeTerrain("grass", movement: 1, walk: true));

            var field = new ForwardFeedInfluenceMap();
            field.Compute(map, new[] { Land(0, 1, Strong) }, new[] { Land(4, 1, Strong) });

            Assert.That(field.GetTension(0, 1), Is.GreaterThan(0.0), "friendly side is positive");
            Assert.That(field.GetTension(4, 1), Is.LessThan(0.0), "enemy side is negative");
            Assert.That(field.IsFrontLine(map[2, 1]), Is.True, "midpoint is a contested front");

            // Gradient points back toward friendly support, or forward toward the enemy.
            Assert.That(field.GetGradientStep(map[2, 1], ascendFriendly: true).X, Is.EqualTo(1));
            Assert.That(field.GetGradientStep(map[2, 1], ascendFriendly: false).X, Is.EqualTo(3));
        }

        [Test]
        public void Compute_IsDeterministic_ForIdenticalState()
        {
            var map = FillMap(6, 4, MakeTerrain("grass", movement: 2, walk: true));
            var friendly = new[] { Land(0, 0, Strong), Land(1, 3, Weak) };
            var enemy = new[] { Land(5, 3, Strong) };

            var first = new ForwardFeedInfluenceMap();
            first.Compute(map, friendly, enemy);

            var second = new ForwardFeedInfluenceMap();
            second.Compute(map, friendly, enemy);

            for (var x = 0; x < 6; x++)
            {
                for (var y = 0; y < 4; y++)
                {
                    Assert.That(second.GetFriendly(x, y), Is.EqualTo(first.GetFriendly(x, y)));
                    Assert.That(second.GetEnemy(x, y), Is.EqualTo(first.GetEnemy(x, y)));
                }
            }
        }

        [Test]
        public void Flood_MatchesSortedSetReference_OnMixedTerrainWithTies()
        {
            var road = MakeTerrain("road", movement: 1, walk: true);
            var hill = MakeTerrain("hill", movement: 2, walk: true);
            var forest = MakeTerrain("forest", movement: 3, walk: true);
            var water = MakeTerrain("water", movement: 1, float_: true, fly: true);
            var mountain = MakeTerrain("mountain", movement: 5, fly: true);
            var palette = new[] { road, hill, forest, road, water, mountain, hill };

            var map = new Tile[23, 17];
            for (var x = 0; x < 23; x++)
            {
                for (var y = 0; y < 17; y++)
                {
                    map[x, y] = new Tile { X = x, Y = y, Terrain = palette[((x * 7) + (y * 3) + (x * y)) % palette.Length] };
                }
            }

            var friendly = new[]
            {
                Land(1, 1, 8.0), Land(1, 1, 4.0), Land(12, 8, Strong), Source(20, 3, 6.0, fly: true),
                Source(5, 14, 10.0, float_: true), Land(-1, 3, Strong)
            };
            var enemy = new[] { Land(21, 15, 20.0), Land(11, 8, 12.0), Source(3, 9, 9.0, walk: true, fly: true) };

            var field = new ForwardFeedInfluenceMap { Lambda = 0.2 };
            for (var pass = 0; pass < 2; pass++)
            {
                field.Compute(map, friendly, enemy);
                var expectedFriendly = ReferenceFlood(map, friendly, 0.2);
                var expectedEnemy = ReferenceFlood(map, enemy, 0.2);
                for (var x = 0; x < 23; x++)
                {
                    for (var y = 0; y < 17; y++)
                    {
                        Assert.That(field.GetRawFriendly(map[x, y]), Is.EqualTo(expectedFriendly[x, y]), $"friendly ({x},{y}) pass {pass}");
                        Assert.That(field.GetRawEnemy(map[x, y]), Is.EqualTo(expectedEnemy[x, y]), $"enemy ({x},{y}) pass {pass}");
                    }
                }

                (friendly, enemy) = (enemy, friendly);
            }
        }

        [Test]
        public void RepeatedCompute_AllocatesOnlyEscapingFields()
        {
            var map = FillMap(32, 32, MakeTerrain("road", movement: 1, walk: true));
            var friendly = new[] { Land(2, 2, Strong), Land(20, 9, Weak), Source(30, 30, 9.0, fly: true) };
            var enemy = new[] { Land(15, 15, Strong), Land(4, 28, 12.0) };
            var field = new ForwardFeedInfluenceMap { Momentum = 0.5 };
            for (var warmup = 0; warmup < 5; warmup++)
            {
                field.Compute(map, friendly, enemy);
            }

            const int Rounds = 10;
            var before = System.GC.GetAllocatedBytesForCurrentThread();
            for (var round = 0; round < Rounds; round++)
            {
                field.Compute(map, friendly, enemy);
            }

            var perCompute = (System.GC.GetAllocatedBytesForCurrentThread() - before) / Rounds;

            // Two raw plus two calibrated 32x32 double fields escape each Compute; scratch,
            // frontier, and momentum history are reused.
            const long EscapingFields = 4 * ((32 * 32 * 8) + 64);
            Assert.That(perCompute, Is.LessThanOrEqualTo(EscapingFields + 512));
        }

        [Test]
        public void RepeatedCompute_ReusesOutputFields()
        {
            var map = FillMap(32, 32, MakeTerrain("road", movement: 1, walk: true));
            var friendly = new[] { Land(2, 2, Strong), Land(20, 9, Weak) };
            var enemy = new[] { Land(15, 15, Strong) };
            var field = new ForwardFeedInfluenceMap();
            for (var warmup = 0; warmup < 3; warmup++)
            {
                field.Compute(map, friendly, enemy);
            }

            var before = System.GC.GetAllocatedBytesForCurrentThread();
            field.Compute(map, friendly, enemy);
            var allocated = System.GC.GetAllocatedBytesForCurrentThread() - before;

            // Less than one 32x32 double field: no output grid is allocated per turn.
            Assert.That(allocated, Is.LessThan(32 * 32 * 8));
        }

        [Test]
        public void ReusedField_MatchesFreshField_WhenReachShrinksOrSourcesVanish()
        {
            var road = MakeTerrain("road", movement: 1, walk: true);
            var hill = MakeTerrain("hill", movement: 3, walk: true);
            var map = new Tile[19, 13];
            for (var x = 0; x < 19; x++)
            {
                for (var y = 0; y < 13; y++)
                {
                    map[x, y] = new Tile { X = x, Y = y, Terrain = (x + y) % 4 == 0 ? hill : road };
                }
            }

            var wide = new[] { Land(1, 1, Strong), Land(17, 11, Strong), Land(9, 6, 20.0) };
            var narrow = new[] { Land(4, 4, Weak) };
            var passes = new[]
            {
                (wide, (InfluenceSource[])wide),
                (narrow, NoSources),
                (NoSources, narrow),
                (wide, narrow)
            };

            var reused = new ForwardFeedInfluenceMap();
            foreach (var (friendly, enemy) in passes)
            {
                reused.Compute(map, friendly, enemy);
                var fresh = new ForwardFeedInfluenceMap();
                fresh.Compute(map, friendly, enemy);
                for (var x = 0; x < 19; x++)
                {
                    for (var y = 0; y < 13; y++)
                    {
                        Assert.That(reused.GetRawFriendly(map[x, y]), Is.EqualTo(fresh.GetRawFriendly(map[x, y])));
                        Assert.That(reused.GetRawEnemy(map[x, y]), Is.EqualTo(fresh.GetRawEnemy(map[x, y])));
                        Assert.That(reused.GetFriendly(x, y), Is.EqualTo(fresh.GetFriendly(x, y)));
                        Assert.That(reused.GetEnemy(x, y), Is.EqualTo(fresh.GetEnemy(x, y)));
                    }
                }
            }
        }

        private static double[,] ReferenceFlood(Tile[,] map, InfluenceSource[] sources, double lambda)
        {
            var width = map.GetLength(0);
            var height = map.GetLength(1);
            var raw = new double[width, height];
            var dist = new double[width, height];
            var strength = new double[width, height];
            var walk = new bool[width, height];
            var flt = new bool[width, height];
            var fly = new bool[width, height];
            for (var x = 0; x < width; x++)
            {
                for (var y = 0; y < height; y++)
                {
                    dist[x, y] = double.PositiveInfinity;
                }
            }

            var frontier = new SortedSet<(double Cost, int X, int Y)>();
            foreach (var s in sources)
            {
                if (s.X < 0 || s.Y < 0 || s.X >= width || s.Y >= height)
                {
                    continue;
                }

                if (dist[s.X, s.Y] != 0.0)
                {
                    dist[s.X, s.Y] = 0.0;
                    frontier.Add((0.0, s.X, s.Y));
                }

                strength[s.X, s.Y] += s.Strength;
                walk[s.X, s.Y] |= s.CanWalk;
                flt[s.X, s.Y] |= s.CanFloat;
                fly[s.X, s.Y] |= s.CanFly;
            }

            var maxCost = -System.Math.Log(0.02) / lambda;
            while (frontier.Count > 0)
            {
                var c = frontier.Min;
                frontier.Remove(c);
                for (var dy = -1; dy <= 1; dy++)
                {
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        var nx = c.X + dx;
                        var ny = c.Y + dy;
                        if ((dx == 0 && dy == 0) || nx < 0 || ny < 0 || nx >= width || ny >= height)
                        {
                            continue;
                        }

                        var terrain = map[nx, ny].Terrain;
                        if (!terrain.CanTraverse(walk[c.X, c.Y], flt[c.X, c.Y], fly[c.X, c.Y]))
                        {
                            continue;
                        }

                        var nd = c.Cost + (fly[c.X, c.Y] ? 1.0 : terrain.MovementCost);
                        if (nd > maxCost || nd >= dist[nx, ny])
                        {
                            continue;
                        }

                        if (!double.IsPositiveInfinity(dist[nx, ny]))
                        {
                            frontier.Remove((dist[nx, ny], nx, ny));
                        }

                        dist[nx, ny] = nd;
                        strength[nx, ny] = strength[c.X, c.Y];
                        walk[nx, ny] = walk[c.X, c.Y];
                        flt[nx, ny] = flt[c.X, c.Y];
                        fly[nx, ny] = fly[c.X, c.Y];
                        frontier.Add((nd, nx, ny));
                    }
                }
            }

            for (var x = 0; x < width; x++)
            {
                for (var y = 0; y < height; y++)
                {
                    if (!double.IsPositiveInfinity(dist[x, y]))
                    {
                        raw[x, y] = strength[x, y] * System.Math.Exp(-lambda * dist[x, y]);
                    }
                }
            }

            return raw;
        }

        private static InfluenceSource Land(int x, int y, double strength) =>
            new InfluenceSource(x, y, strength, canWalk: true, canFloat: false, canFly: false);

        private static InfluenceSource Source(int x, int y, double strength, bool walk = false, bool float_ = false, bool fly = false) =>
            new InfluenceSource(x, y, strength, walk, float_, fly);

        private static Tile[,] FillMap(int width, int height, Terrain terrain)
        {
            var map = new Tile[width, height];
            for (var x = 0; x < width; x++)
            {
                for (var y = 0; y < height; y++)
                {
                    map[x, y] = new Tile { X = x, Y = y, Terrain = terrain };
                }
            }

            return map;
        }

        private static Terrain MakeTerrain(string name, int movement, bool walk = false, bool float_ = false, bool fly = false)
        {
            return Terrain.Create(new TerrainInfo
            {
                ShortName = name,
                DisplayName = name,
                Movement = movement,
                AllowWalk = walk,
                AllowFloat = float_,
                AllowFlight = fly
            });
        }
    }
}
