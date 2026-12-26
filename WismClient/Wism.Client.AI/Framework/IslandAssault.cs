using System;
using System.Collections.Generic;
using System.Linq;
using Wism.Client.Commands;
using Wism.Client.Commands.Armies;
using Wism.Client.Commands.Cities;
using Wism.Client.Commands.Players;
using Wism.Client.Common;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;

namespace Wism.Client.AI.Framework
{
    // A ground stack cannot bid on a city across open water. When the mainland
    // is secure, fund a flying force and gather it beside one target at a time.
    internal sealed class IslandAssault
    {
        private readonly ControllerProvider controllers;
        private readonly HashSet<int> ordered = new HashSet<int>();
        private Player player;
        private int turn;
        private bool active;
        private bool productionPlanned;
        private HashSet<Tile> mainland;

        internal IslandAssault(ControllerProvider controllers) => this.controllers = controllers;

        internal bool TryPlan(World world, List<ICommandAction> commands)
        {
            var current = Game.Current.GetCurrentPlayer();
            if (current == null || current.IsHuman || current.IsDead) return false;
            if (player != current || turn != current.Turn)
            {
                player = current;
                turn = player.Turn;
                ordered.Clear();
                productionPlanned = false;
                active = CanInvade(world);
                if (active)
                {
                    commands.Add(new ReviewProductionCommand(controllers.CityController, player));
                    return true;
                }
            }
            if (!active) return false;

            var target = world.GetCities().Where(IsEnemy)
                .OrderBy(city => city.MusterArmies().Sum(a => a.Strength))
                .ThenBy(city => city.ShortName, StringComparer.Ordinal).FirstOrDefault();
            if (target == null) return true;

            var armies = player.GetArmies();
            var flyers = armies.Where(a => a.CanFly && !(a is Hero)).ToList();
            if (!productionPlanned)
            {
                PlanProduction(commands, armies, flyers.Count);
                productionPlanned = true;
                if (commands.Count > 0) return true;
            }
            PlanFlight(commands, target, flyers);
            return true;
        }

        private bool IsEnemy(City city) =>
            city.Player != null && city.Player != player && !city.Player.IsDead && city.Clan.ShortName != "Neutral";

        private bool CanInvade(World world)
        {
            if (Game.Current.Players.Count(p => !p.IsDead) != 2) return false;
            var cities = world.GetCities();
            var owned = player.GetCities();
            if (owned.Count * 2 <= cities.Count || !cities.Any(IsEnemy)) return false;

            // Use the largest concentration of friendly cities as the home component.
            // A captured beachhead must not terminate the operation.
            var remaining = new HashSet<Tile>(owned.Select(c => c.Tile));
            int largest = 0;
            mainland = null;
            foreach (var city in owned)
            {
                if (!remaining.Contains(city.Tile)) continue;
                var land = ConnectedLand(city.Tile);
                int count = remaining.RemoveWhere(land.Contains);
                if (count > largest) { largest = count; mainland = land; }
            }
            if (mainland == null || cities.Any(c => IsEnemy(c) && mainland.Contains(c.Tile))) return false;
            if (Game.Current.Players.Where(p => p != player && !p.IsDead)
                .Any(p => p.GetArmies().Any(a => mainland.Contains(a.Tile)))) return false;
            return owned.Any(c => c.Barracks.GetProductionKinds().Any(IsFlying)) ||
                   player.GetArmies().Any(a => a.CanFly && !(a is Hero));
        }

        private static HashSet<Tile> ConnectedLand(Tile origin)
        {
            // Overestimate ground reachability. Mountains are not evidence of a sea crossing.
            var seen = new HashSet<Tile> { origin };
            var queue = new Queue<Tile>();
            queue.Enqueue(origin);
            while (queue.Count > 0)
            {
                foreach (var tile in queue.Dequeue().GetNineGrid())
                    if (tile != null && tile.Terrain.ShortName != "Water" && seen.Add(tile)) queue.Enqueue(tile);
            }
            return seen;
        }

        private static bool IsFlying(ProductionInfo kind) =>
            kind.TurnsToProduce > 0 && ModFactory.FindArmyInfo(kind.ArmyInfoName)?.CanFly == true;

        private void PlanProduction(List<ICommandAction> commands, List<Army> armies, int flying)
        {
            var cities = player.GetCities();
            var training = cities.Select(c => c.Barracks.ArmyInTraining).Where(a => a != null).ToList();
            var needed = Army.MaxArmies * 2 - flying - training.Count(a => a.ArmyInfo.CanFly);
            if (needed <= 0) return;

            var options = cities.Where(c => !c.Barracks.ProducingArmy())
                .SelectMany(c => c.Barracks.GetProductionKinds().Where(IsFlying)
                    .Select(kind => new { City = c, Kind = kind }))
                .OrderByDescending(option => option.Kind.Strength)
                .ThenBy(option => option.Kind.TurnsToProduce)
                .ThenBy(option => option.City.ShortName, StringComparer.Ordinal)
                .GroupBy(option => option.City).Select(group => group.First()).Take(needed).ToList();
            if (options.Count == 0) return;

            int cash = player.Gold;
            int surplus = player.GetIncome() - player.GetUpkeep() - training.Sum(a => a.Upkeep);
            foreach (var option in options)
            {
                int cost = option.Kind.Upkeep;
                var info = ModFactory.FindArmyInfo(option.Kind.ArmyInfoName);
                if (cost > cash || cost > surplus || !option.City.Barracks.CanStartProduction(info)) continue;
                commands.Add(new StartProductionCommand(controllers.CityController, option.City, info));
                cash -= cost;
                surplus -= cost;
            }

            // Only retire surplus field troops, never garrisons, heroes or special units.
            // Free at most one stack's worth per turn and stop when the next order is funded.
            int reserve = options.Min(o => o.Kind.Upkeep);
            if (surplus >= reserve || commands.Count >= needed) return;
            var retire = new List<Army>();
            foreach (var army in armies.Where(a => a.CanWalk && !a.CanFly && !a.CanFloat && !(a is Hero) &&
                !a.IsSpecial() && !a.IsDefending && a.Upkeep > 0 && mainland.Contains(a.Tile) &&
                !a.Tile.HasCity() && !a.Tile.IsTower()).OrderBy(a => a.Strength).ThenBy(a => a.Id))
            {
                retire.Add(army);
                surplus += army.Upkeep;
                if (surplus >= reserve || retire.Count == Army.MaxArmies) break;
            }
            if (retire.Count > 0)
            {
                var command = new DisbandArmiesCommand(controllers.ArmyController, retire);
                if (command.Preview().CanExecute) commands.Add(command);
            }
        }

        private void PlanFlight(List<ICommandAction> commands, City city, List<Army> flyers)
        {
            var perimeter = city.GetTiles().SelectMany(t => t.GetNineGrid().Cast<Tile>())
                .Where(t => t != null && !t.HasCity() && (!t.HasArmies() || t.Armies.All(a => a.Player == player)))
                .Distinct().OrderByDescending(t => flyers.Count(a => a.Tile == t))
                .ThenBy(t => t.X).ThenBy(t => t.Y).ToList();
            int required = Math.Min(Army.MaxArmies, Math.Max(1, city.MusterArmies().Count));
            // With no way to train reinforcements, use the force that exists.
            if (flyers.Count < required && !player.GetCities().Any(c => c.Barracks.GetProductionKinds().Any(IsFlying)))
                required = flyers.Count;
            var groups = flyers.Where(a => a.MovesRemaining > 0 && !ordered.Contains(a.Id))
                .GroupBy(a => a.Tile).OrderByDescending(g => g.Count()).ThenBy(g => g.Key.X).ThenBy(g => g.Key.Y);
            foreach (var group in groups)
            {
                var stack = group.OrderBy(a => a.Id).ToList();
                var adjacent = city.GetTiles().FirstOrDefault(t => t.IsNeighbor(group.Key));
                if (adjacent != null && stack.Count >= required && adjacent.CanAttackHere(stack))
                {
                    stack.ForEach(a => ordered.Add(a.Id));
                    AiUtilities.GenerateAttackCommands(controllers.ArmyController, stack, commands, adjacent);
                    return;
                }
                if (perimeter.FirstOrDefault() == group.Key) continue;
                var destination = perimeter.FirstOrDefault(t => t != group.Key && t.HasRoom(stack.Count) && t.CanTraverseHere(stack));
                if (destination == null) continue;
                stack.ForEach(a => ordered.Add(a.Id));
                AiUtilities.GenerateMoveCommands(controllers.ArmyController, stack, commands, destination);
                if (commands.Count != 0) return;
            }
        }
    }
}
