using System;
using System.Collections.Generic;
using System.Linq;
using Wism.Client.Common;
using Wism.Client.Comparers;
using Wism.Client.Core.Armies.WarStrategies.CombatModifiers;
using Wism.Client.MapObjects;

namespace Wism.Client.Core.Armies.WarStrategies
{
    /// <summary>
    ///     Default Warlords combat rules.
    /// </summary>
    public class DefaultWarStrategy : IWarStrategy
    {
        private const int MaxNoHitExchanges = 512;
        private const int TowerDefenseBonus = 2;

        /// <summary>
        ///     Combat is resolved. Attacking and Defending armies are sorted on the display with
        ///     the most valuable armies on the right hand side.Combat is a series of one-on-one
        ///     engagements between the left-most army of each side.Each combat is fought to the
        ///     death with the survivor going on to fight his opponents' next army. The battle
        ///     ends when one side is eliminated.The battle mechanics work like this. Each army
        ///     rolls a ten-sided die (1-10). The result is low if the die roll is less than or
        ///     equal to his opponent's AS (or DS as the case may be). The result is high if the
        ///     die roll is greater than his opponent's AS (or DS).
        ///     1) If both rolls are high or both rolls are low, then the step is repeated.
        ///     2) If one rolls low and the other rolls high, then the low roller takes 1 hit.
        ///     3) If the defender rolls high and the attacker rolls low, the defender takes 1 hit.
        ///     As soon as an army receives 2 hits it is destroyed.
        /// </summary>
        /// <param name="tile">Tile that is being attacked.</param>
        /// <returns>True if attacker wins; false otherwise.</returns>
        public bool Attack(List<Army> attackers, Tile tile)
        {
            RequireLegalAttackers(attackers, tile);
            var defenders = GetDefenders(attackers, tile);

            // Attack armys one-at-a-time to the death!
            while (attackers.Count > 0 && defenders.Count > 0)
            {
                if (this.AttackOnce(attackers, tile))
                {
                    Log.WriteLine(Log.TraceLevel.Information, "Attacker killed one army.");
                }
                else
                {
                    Log.WriteLine(Log.TraceLevel.Information, "Defender killed one army.");
                }

                // Refresh the list
                defenders = attackers.Count > 0
                    ? GetDefenders(attackers, tile)
                    : new List<Army>();
            }

            return attackers.Count > 0;
        }

        /// <summary>
        ///     Combat is begun. Attacking and Defending armies are sorted on the display with
        ///     the most valuable armies on the right hand side. Combat is a single one-on-one
        ///     engagement between the left-most army of each side. Combat is fought to the
        ///     death with the survivor going on to fight his opponents's next army. The battle
        ///     mecanics work like this. Each army rolls a ten-sided die (1-10). The result is
        ///     low if the die roll is less than or equal to his opponent's AS (or DS as the
        ///     case may be). The result is high if thedie roll is greater than his opponent's
        ///     AS (or DS).
        ///     1) If both rolls are high or both rolls are low, then the step is repeated.
        ///     2) If one rolls low and the other rolls high, then the low roller takes 1 hit.
        ///     3) If the defender rolls high and the attacker rolls low, the defender takes 1 hit.
        ///     As soon as an army receives 2 hits it is destroyed.
        /// </summary>
        /// <param name="target">Tile that is being attacked.</param>
        /// <returns>True if attacker wins; false otherwise.</returns>
        public bool AttackOnce(List<Army> attackers, Tile target)
        {
            this.AttackOnce(attackers, target, out var wasSuccessful);

            return wasSuccessful;
        }

        public bool AttackOnce(List<Army> attackers, Tile target, out bool wasSuccessful)
        {
            if (attackers is null)
            {
                throw new ArgumentNullException(nameof(attackers));
            }

            if (target is null)
            {
                throw new ArgumentNullException(nameof(target));
            }

            RequireLegalAttackers(attackers, target);
            PrepareArmiesForAttack(attackers, target, out var defenders, out var compositeAFCM, out var compositeDFCM);

            // Attacking an empty city owned by a player always succeeds
            if (defenders.Count == 0 && target.HasCity())
            {
                wasSuccessful = true;
            }
            // Attacking another army
            else
            {
                wasSuccessful = AttackOnceInternal(defenders, attackers, compositeAFCM, compositeDFCM);
            }

            if (this.BattleContinues(defenders, attackers))
            {
                // Keep fighting
                return true;
            }

            // Battle is over
            ResetHitPoints(defenders, attackers);
            return false;
        }

        public bool BattleContinues(List<Army> defenders, List<Army> attacker)
        {
            return attacker.Count > 0 && defenders.Count > 0;
        }

        private static void RequireLegalAttackers(List<Army> attackers, Tile target)
        {
            if (attackers == null) throw new ArgumentNullException(nameof(attackers));
            if (target == null) throw new ArgumentNullException(nameof(target));
            if (attackers.Count == 0 || attackers.Any(army => !target.CanArmyAttackTerrain(army)))
                throw new ArgumentException("Attacking force contains no legal force or a naval land attacker.", nameof(attackers));
        }

        private static void PrepareArmiesForAttack(List<Army> attackers, Tile target,
            out List<Army> defenders, out int compositeAFCM, out int compositeDFCM)
        {
            // Muster all armys from composite tile (i.e. city) to defend
            defenders = GetDefenders(attackers, target);

            // Calculate composite modifiers
            compositeAFCM = ForceCombatModifier.Attack(attackers, target);
            compositeDFCM = ForceCombatModifier.Defense(defenders, target);

            // City defense bonus added once for the whole defending force (Warlords DFCM rule).
            // Neutral cities already defend with a generated neutral garrison whose strength is
            // equal to the city defense rating, so applying the city bonus again would double-count.
            if (target.HasCity() && target.City.Clan.ShortName != "Neutral")
            {
                compositeDFCM += target.City.Defense;
            }

            // Tower defense bonus: fixed +2 when defenders occupy a tower tile
            if (target.Terrain.ShortName == "Tower")
            {
                compositeDFCM += TowerDefenseBonus;
            }

            // Apply army-specific terrain modifiers (e.g. elves like forests)
            ApplyArmyTerrainModifiers(attackers, target);
            ApplyArmyTerrainModifiers(defenders, target);
        }

        private static List<Army> GetDefenders(List<Army> attackers, Tile target)
        {
            var attackerClan = attackers[0].Clan;
            return target.MusterArmy()
                .Where(army => army.Clan != attackerClan)
                .ToList();
        }

        private static void ResetHitPoints(List<Army> defenders, List<Army> attackers)
        {
            attackers.ForEach(u => u.Reset());
            defenders.ForEach(u => u.Reset());
        }

        private static bool AttackOnceInternal(List<Army> defenders, List<Army> attackers, int compositeAFCM,
            int compositeDFCM)
        {
            // Order attackers by strength from weakest to strongest
            var defendingTile = defenders[0].Tile;
            attackers.Sort(new ByArmyBattleOrder(defendingTile));
            defenders.Sort(new ByArmyBattleOrder(defendingTile));

            var currentAttacker = attackers[0];
            var currentDefender = defenders[0];

            // Max strength of 9 due to die of 10
            var attackStrength = Math.Min(compositeAFCM + currentAttacker.ModifiedStrength, 9);
            var defenseStrength = Math.Min(compositeDFCM + currentDefender.ModifiedStrength, 9);

            var attackSucceeded = AttackRoll(currentAttacker, attackStrength, currentDefender, defenseStrength);
            if (attackSucceeded)
            {
                // Current attacker won
                Log.WriteLine(Log.TraceLevel.Information, "Current attacker won.");
                currentDefender.Kill();
                defenders.Remove(currentDefender);
            }
            else
            {
                // Current attacker lost
                Log.WriteLine(Log.TraceLevel.Information, "Current attacker lost.");
                currentAttacker.Kill();
                attackers.Remove(currentAttacker);
            }

            return attackSucceeded;
        }

        /// <summary>
        ///     Apply unit-type terrain affinity; clan affinity is already in the force modifier.
        ///     Armies fighting in their preferred terrain get a bonus; in disfavored terrain, a penalty.
        /// </summary>
        private static void ApplyArmyTerrainModifiers(IList<Army> armies, Tile target)
        {
            foreach (var army in armies)
            {
                var terrainBonus = army.GetTerrainCombatModifier(target);
                army.ModifiedStrength = Math.Max(1, army.Strength + terrainBonus);
            }
        }

        private static bool AttackRoll(Army attacker, int attackStrength, Army defender, int defenseStrength)
        {
            var random = Game.Current.Random;

            var noHitExchanges = 0;
            while (true)
            {
                // Have we won?
                if (defender.HitPoints <= 0)
                {
                    return true;
                }

                // Have we lost?
                if (attacker.HitPoints <= 0)
                {
                    return false;
                }

                // No? Then keep fighting!
                var attackerRoll = random.Next(1, 11); // Roll 10 sided die
                var defenderRoll = random.Next(1, 11); // Roll 10 sided die

                var attackerRollLow = attackerRoll <= defenseStrength;
                var defenderRollLow = defenderRoll <= attackStrength;

                // Attacker took a hit
                if (attackerRollLow && !defenderRollLow)
                {
                    attacker.HitPoints--;
                    noHitExchanges = 0;
                }
                // Defender took a hit
                else if (!attackerRollLow && defenderRollLow)
                {
                    defender.HitPoints--;
                    noHitExchanges = 0;
                }
                else if (++noHitExchanges >= MaxNoHitExchanges)
                {
                    ResolveStalledExchange(attacker, attackStrength, defender, defenseStrength);
                    noHitExchanges = 0;
                }
            }
        }

        private static void ResolveStalledExchange(Army attacker, int attackStrength, Army defender, int defenseStrength)
        {
            if (attackStrength > defenseStrength)
            {
                defender.HitPoints--;
            }
            else if (defenseStrength > attackStrength)
            {
                attacker.HitPoints--;
            }
            else if (Game.Current.Random.Next(0, 2) == 0)
            {
                attacker.HitPoints--;
            }
            else
            {
                defender.HitPoints--;
            }
        }
    }
}
