using System;
using System.Collections.Generic;
using System.Linq;
using Wism.Client.Commands.Armies;
using Wism.Client.Core;
using Wism.Client.MapObjects;

namespace Wism.Client.AI.Framework
{
    // A rally is only a reason to wait for one planning pass. Commit a hero
    // only when the actual march and the hero can both arrive ready to fight.
    internal static class AssaultSupport
    {
        internal static bool TryJoin(MoveOnceCommand heroOrder, IEnumerable<MoveOnceCommand> marches, World world)
        {
            var hero = (Hero)heroOrder.Armies[0];
            foreach (var march in marches)
            {
                var front = world.Map[march.X, march.Y];
                if (Distance(hero.Tile, march.Armies[0].Tile) > hero.MovesRemaining / 2 || front.HasCity() || !front.HasRoom(march.Armies.Count + 1) ||
                    !CanArriveReady(march.Armies, march.Path, front)) continue;

                var enemy = RivalAtFront(hero, march.Armies, front);
                if (enemy == null || Distance(hero.Tile, front) + 2 > hero.MovesRemaining) continue;
                Game.Current.PathingStrategy.FindShortestRoute(world.Map, heroOrder.Armies, front,
                    out var path, out _, ignoreClan: false);
                if (!CanArriveReady(heroOrder.Armies, path, front)) continue;
                heroOrder.X = front.X;
                heroOrder.Y = front.Y;
                heroOrder.Path = path;
                heroOrder.RevalidateFriendlyCapacity = true;
                return true;
            }
            return false;
        }

        internal static bool WaitForRally(Hero hero, IEnumerable<MoveOnceCommand> rallies, World world)
        {
            foreach (var move in rallies)
            {
                var assembly = world.Map[move.X, move.Y];
                if (assembly.HasCity() || Distance(hero.Tile, assembly) > hero.MovesRemaining / 2 ||
                    !move.Armies[0].Tile.IsNeighbor(assembly)) continue;
                var troops = assembly.GetAllArmies().Where(a => a.Player == hero.Player && !a.IsDead &&
                    !a.IsDefending && a.MovesRemaining > 0).Concat(move.Armies).Distinct().ToList();
                if (troops.Count < 3 || troops.Any(a => a is Hero)) continue;
                if (Game.Current.Players.Any(p => p != hero.Player && !p.IsDead &&
                    p.GetCities().Any(c => Distance(assembly, c.Tile) <= troops.Min(a => a.MovesRemaining) &&
                        Distance(hero.Tile, c.Tile) < hero.MovesRemaining && CanSupport(troops, c)))) return true;
            }
            return false;
        }

        private static City RivalAtFront(Hero hero, List<Army> troops, Tile front) =>
            Game.Current.Players.Where(p => p != hero.Player && !p.IsDead)
                .SelectMany(p => p.GetCities())
                .FirstOrDefault(c => c.GetTiles().Any(t => t.IsNeighbor(front)) && CanSupport(troops, c));

        private static bool CanSupport(List<Army> troops, City city)
        {
            var defenders = city.MusterArmies();
            return defenders.Count >= 3 && defenders.Count <= troops.Count &&
                   defenders.Sum(a => a.Strength) <= troops.Sum(a => a.Strength);
        }

        private static int Distance(Tile a, Tile b) => Math.Max(Math.Abs(a.X-b.X), Math.Abs(a.Y-b.Y));

        private static bool CanArriveReady(List<Army> troops, IList<Tile> path, Tile front) =>
            path != null && path.Count > 1 && path[0] == troops[0].Tile && path[path.Count-1] == front &&
            troops.All(a => !a.CanFly && a.MovesRemaining >= 2 + path.Skip(1).Sum(t => a.GetEffectiveMovementCost(t)));
    }
}
