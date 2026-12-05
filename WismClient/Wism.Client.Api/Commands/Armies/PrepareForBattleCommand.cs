using System;
using System.Collections.Generic;
using System.Linq;
using Wism.Client.Common;
using Wism.Client.Comparers;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Companion.Shared.Events;
using Wism.Companion.Shared.Models;

namespace Wism.Client.Commands.Armies
{
    public class PrepareForBattleCommand : ArmyCommand
    {
        private readonly List<MapObjects.Army> requestedArmies;

        public PrepareForBattleCommand(ArmyController armyController, List<MapObjects.Army> armies, int x, int y)
            : base(armyController, armies)
        {
            this.X = x;
            this.Y = y;
            this.requestedArmies = new List<MapObjects.Army>(armies);
            var participants = World.Current.Map[x, y].GetAttackParticipants(armies);
            // Keep an illegal navy-only request intact so execution can refuse it without mutation.
            this.Armies = participants.Count > 0 ? participants : new List<MapObjects.Army>(armies);
            this.Defenders = World.Current.Map[this.X, this.Y].MusterArmy();
            this.Defenders.Sort(new ByArmyBattleOrder(World.Current.Map[this.X, this.Y]));
            this.Armies.Sort(new ByArmyBattleOrder(World.Current.Map[this.X, this.Y]));
        }

        public int X { get; set; }
        public int Y { get; set; }

        public List<MapObjects.Army> Defenders { get; set; }

        protected override ActionState ExecuteInternal()
        {
            if (this.Armies == null || this.Armies.Count == 0)
            {
                return ActionState.Failed;
            }

            var targetTile = World.Current.Map[this.X, this.Y];
            if (targetTile == null || this.Armies.Any(army => !targetTile.CanArmyAttackTerrain(army)) ||
                !targetTile.CanAttackHere(this.Armies))
            {
                return ActionState.Failed;
            }

            if (this.Armies.Count != this.requestedArmies.Count)
            {
                var selected = Game.Current.GetSelectedArmies();
                if (Game.Current.GameState != GameState.SelectedArmy || selected == null ||
                    selected.Count != this.requestedArmies.Count || this.requestedArmies.Except(selected).Any())
                    return ActionState.Failed;

                // Commit the carrier at sea, then select only the landing force.
                Game.Current.DeselectArmies();
                Game.Current.SelectArmies(this.Armies);
            }

            return this.ArmyController.PrepareForBattle();
        }

        public override string ToString()
        {
            return $"Command: Prepare for battle of {ArmyUtilities.ArmiesToString(this.Armies)} against " +
                   $"{World.Current.Map[this.X, this.Y]}";
        }

        public override CommandExecutedEvent ToExecutedEvent(ActionState result)
        {
            var attacker = Armies.FirstOrDefault();
            var tile = World.Current.Map[this.X, this.Y];

            return new CommandExecutedEvent
            {
                CommandType = nameof(PrepareForBattleCommand),
                ActorId = attacker?.ShortName ?? "Unknown",
                TargetId = Defenders.FirstOrDefault()?.ShortName,
                TargetPosition = new PositionDto { X = this.X, Y = this.Y },
                Result = result.ToString(),
                Timestamp = DateTime.UtcNow,
                Parameters = new Dictionary<string, object>
                {
                    { "Attackers", Armies.Count },
                    { "Defenders", Defenders.Count },
                    { "Terrain", tile?.Terrain?.ToString() ?? "Unknown" },
                    { "Tile", tile?.ToString() ?? $"({this.X},{this.Y})" }
                }
            };
        }
    }
}
