using System.Collections.Generic;
using System.Text;
using Wism.Client.Core;
using Wism.Client.Core.Armies.WarStrategies.CombatModifiers;
using Wism.Client.Factories;
using Wism.Client.Modules.Infos;

namespace Wism.Client.MapObjects
{
    public class Army : MapObject
    {
        public const int MaxArmies = 8;
        public const int MaxStrength = 9;

        internal Army()
        {
        }

        internal ArmyInfo Info { get; set; }

        public int Upkeep { get; set; }
        public int Strength { get; set; }
        public int MovesRemaining { get; set; }
        public Clan Clan => this.Player.Clan;
        public bool IsDead { get; set; }
        public int Moves { get; internal set; }
        public List<Location> BlessedAt { get; set; } = new List<Location>();

        public string KindName => this.Info.DisplayName;
        public override string ShortName => this.Info.ShortName;

        // Traversal info
        public virtual bool CanWalk => this.Info.CanWalk;
        public virtual bool CanFloat => this.Info.CanFloat;
        public virtual bool CanFly => this.Info.CanFly;

        // Ephemeral properties used during combat only
        public int HitPoints { get; set; }
        public int ModifiedStrength { get; set; }
        public bool IsDefending { get; internal set; }

        // A new arrival may be cycled independently of its stationary garrison.
        internal bool NewAtGarrison { get; set; }

        public void Defend()
        {
            this.NewAtGarrison = false;
            this.IsDefending = true;
        }

        public virtual void Kill()
        {
            this.IsDead = true;
            this.Player.KillArmy(this);
        }

        public bool IsSpecial()
        {
            return this.Info.IsSpecial;
        }

        public void Reset()
        {
            this.HitPoints = ArmyFactory.DefaultHitPoints;
            this.ModifiedStrength = this.Strength;
        }

        public virtual int GetAttackModifier(Tile target)
        {
            var attackerModifier = AttackModifier.Calculate(this, target);

            return attackerModifier;
        }

        private static readonly ICombatModifier AttackModifier = new AttackingForceCombatModifier();
        private static readonly ICombatModifier DefenseModifier = new DefendingForceCombatModifer();

        public virtual int GetDefenseModifier()
        {
            var defenderModifier = DefenseModifier.Calculate(this, this.Tile);

            return defenderModifier;
        }

        /// <summary>
        ///     Returns the flying cost shared by movement and threat estimates.
        /// </summary>
        public static int FlightCost(Tile tile)
        {
            if (Game.CurrentOrNull?.IsImportedClassic != true) return 1;
            var terrain = tile.Terrain.ShortName;
            if (tile.HasCity() || terrain == "Castle" || terrain == "Road" || terrain == "Bridge") return 1;
            return terrain == "Mountain" ? 3 : 2;
        }

        public int GetEffectiveMovementCost(Tile tile)
        {
            if (this.CanFly) return FlightCost(tile);
            if (this.Info.TerrainMovementCosts != null &&
                this.Info.TerrainMovementCosts.TryGetValue(tile.Terrain.ShortName, out var cost) && cost > 0)
                return this.ShortName == "Navy" && tile.Terrain.ShortName == "Water" && cost == 1 && IsCoastalWater(tile) ? 2 : cost;
            return tile.Terrain.MovementCost;
        }

        private static bool IsCoastalWater(Tile tile)
        {
            if (Game.CurrentOrNull?.IsImportedClassic == true && tile.ImportedShore.HasValue)
                return tile.ImportedShore.Value;
            var map = World.CurrentOrNull?.Map;
            if (map == null) return false;
            // Detached maps used by tools are not the live world's coastline.
            if (tile.X < 0 || tile.Y < 0 || tile.X >= map.GetLength(0) || tile.Y >= map.GetLength(1) ||
                !ReferenceEquals(map[tile.X, tile.Y], tile)) return false;
            for (var x = System.Math.Max(0, tile.X - 1); x <= System.Math.Min(map.GetLength(0) - 1, tile.X + 1); x++)
            for (var y = System.Math.Max(0, tile.Y - 1); y <= System.Math.Min(map.GetLength(1) - 1, tile.Y + 1); y++)
            {
                var terrain = map[x, y]?.Terrain;
                if (terrain != null && !terrain.CanTraverse(false, true, false) &&
                    (terrain.CanTraverse(true, false, false) || terrain.CanTraverse(false, false, true))) return true;
            }
            return false;
        }

        public int GetTerrainCombatModifier(Tile tile)
        {
            return this.Info.TerrainCombatModifiers != null &&
                this.Info.TerrainCombatModifiers.TryGetValue(tile.Terrain.ShortName, out var modifier)
                ? modifier : 0;
        }

        public string ToStringVerbose()
        {
            var sb = new StringBuilder();

            sb.AppendLine($"Type: {this.GetType()}");
            sb.AppendLine($"ID: {this.Id}");
            sb.AppendLine($"Name: {this.ShortName}");
            sb.AppendLine($"Clan: {this.Clan}");

            if (this.IsDead)
            {
                sb.AppendLine("Status: Dead");
            }
            else
            {
                sb.AppendLine($"Moves Remaining: {this.MovesRemaining}");
                sb.AppendLine($"Location: ({this.X},{this.Y})");
                sb.AppendLine("Status: Alive");
            }

            return sb.ToString();
        }
    }
}
