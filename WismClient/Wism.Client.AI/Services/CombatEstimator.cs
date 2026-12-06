using System;
using System.Collections.Generic;
using System.Linq;
using Wism.Client.Comparers;
using Wism.Client.Core;
using Wism.Client.Core.Armies.WarStrategies.CombatModifiers;
using Wism.Client.MapObjects;

namespace Wism.Client.AI.Services
{
    public class CombatEstimator
    {
        // Per-thread scratch lists: estimates never escape these lists and EstimateAttack is not re-entrant.
        [ThreadStatic] private static List<Army> attackerScratch;
        [ThreadStatic] private static List<Army> defenderScratch;

        // The defending side of an estimate depends only on the board, the target tile and the attacking
        // clan. While a read-only planning decision is active it is computed once per (tile, clan).
        [ThreadStatic] private static Dictionary<(Tile Tile, Clan Clan), DefenderSide> decisionDefenders;

        private sealed class DefenderSide
        {
            public Army[] Ordered;
            public int Modifier;
        }

        // Scope only command planning; dispose before any command changes the world. A nested call
        // keeps the outer scope and returns null.
        internal static IDisposable BeginDecision()
        {
            if (decisionDefenders != null) return null;
            decisionDefenders = new Dictionary<(Tile, Clan), DefenderSide>();
            return new DecisionScope();
        }

        private sealed class DecisionScope : IDisposable
        {
            private bool disposed;

            public void Dispose()
            {
                if (this.disposed) return;
                this.disposed = true;
                decisionDefenders = null;
            }
        }

        public CombatEstimate EstimateAttack(List<Army> attackers, Tile targetTile)
        {
            if (attackers == null || attackers.Count == 0 || targetTile == null)
            {
                return CombatEstimate.NoAttack;
            }

            var orderedAttackers = attackerScratch ?? (attackerScratch = new List<Army>());
            var defenders = defenderScratch ?? (defenderScratch = new List<Army>());
            attackerScratch = null;
            defenderScratch = null;
            try
            {
                return this.EstimateAttack(attackers, targetTile, orderedAttackers, defenders);
            }
            finally
            {
                orderedAttackers.Clear();
                defenders.Clear();
                attackerScratch = orderedAttackers;
                defenderScratch = defenders;
            }
        }

        private CombatEstimate EstimateAttack(List<Army> attackers, Tile targetTile, List<Army> orderedAttackers,
            List<Army> defenders)
        {
            var attackerClan = attackers[0].Clan;
            var cache = decisionDefenders;
            if (cache == null)
            {
                return this.EstimateAttackUncached(attackers, targetTile, orderedAttackers, defenders, attackerClan);
            }

            if (!cache.TryGetValue((targetTile, attackerClan), out var side))
            {
                MusterOrderedDefenders(targetTile, attackerClan, defenders);
                side = new DefenderSide
                {
                    Ordered = defenders.ToArray(),
                    Modifier = defenders.Count == 0 ? 0 : ForceCombatModifier.Defense(defenders, targetTile)
                };
                cache.Add((targetTile, attackerClan), side);
            }

            if (side.Ordered.Length == 0)
            {
                return EmptyDefenseEstimate(attackers, targetTile, attackerClan);
            }

            orderedAttackers.AddRange(attackers);
            orderedAttackers.Sort(new ByArmyBattleOrder(targetTile));
            var attackerModifier = ForceCombatModifier.Attack(orderedAttackers, targetTile);
            return Estimate(orderedAttackers, side.Ordered, targetTile, attackerModifier, side.Modifier);
        }

        private CombatEstimate EstimateAttackUncached(List<Army> attackers, Tile targetTile, List<Army> orderedAttackers,
            List<Army> defenders, Clan attackerClan)
        {
            MusterOrderedDefenders(targetTile, attackerClan, defenders);
            if (defenders.Count == 0)
            {
                return EmptyDefenseEstimate(attackers, targetTile, attackerClan);
            }

            orderedAttackers.AddRange(attackers);
            orderedAttackers.Sort(new ByArmyBattleOrder(targetTile));

            var attackerModifier = ForceCombatModifier.Attack(orderedAttackers, targetTile);
            var defenderModifier = ForceCombatModifier.Defense(defenders, targetTile);
            return Estimate(orderedAttackers, defenders, targetTile, attackerModifier, defenderModifier);
        }

        private static void MusterOrderedDefenders(Tile targetTile, Clan attackerClan, List<Army> defenders)
        {
            // Same list as MusterArmy, then filtered in place, preserving order.
            targetTile.MusterArmyInto(defenders);
            var kept = 0;
            for (var i = 0; i < defenders.Count; i++)
            {
                if (defenders[i].Clan != attackerClan)
                {
                    defenders[kept++] = defenders[i];
                }
            }

            defenders.RemoveRange(kept, defenders.Count - kept);
            if (defenders.Count > 0)
            {
                defenders.Sort(new ByArmyBattleOrder(targetTile));
            }
        }

        private static CombatEstimate EmptyDefenseEstimate(List<Army> attackers, Tile targetTile, Clan attackerClan)
        {
            var emptyEnemyCity = targetTile.HasCity() && targetTile.City.Clan != attackerClan;
            return new CombatEstimate(emptyEnemyCity ? 1.0 : 0.0, attackers.Count, 0);
        }

        private static CombatEstimate Estimate(List<Army> orderedAttackers, IReadOnlyList<Army> orderedDefenders,
            Tile targetTile, int attackerModifier, int defenderModifier)
        {
            var probabilityCache = new double?[orderedAttackers.Count + 1, orderedDefenders.Count + 1];
            var winProbability = EstimateStackWinProbability(
                orderedAttackers,
                orderedDefenders,
                targetTile,
                attackerModifier,
                defenderModifier,
                0,
                0,
                probabilityCache);

            return new CombatEstimate(winProbability, orderedAttackers.Count, orderedDefenders.Count);
        }

        private static double EstimateStackWinProbability(
            IReadOnlyList<Army> attackers,
            IReadOnlyList<Army> defenders,
            Tile targetTile,
            int attackerModifier,
            int defenderModifier,
            int attackerIndex,
            int defenderIndex,
            double?[,] probabilityCache)
        {
            if (defenderIndex >= defenders.Count)
            {
                return 1.0;
            }

            if (attackerIndex >= attackers.Count)
            {
                return 0.0;
            }

            var cached = probabilityCache[attackerIndex, defenderIndex];
            if (cached.HasValue)
            {
                return cached.Value;
            }

            var attackStrength = ClampCombatStrength(Math.Max(1, attackers[attackerIndex].Strength +
                attackers[attackerIndex].GetTerrainCombatModifier(targetTile)) + attackerModifier);
            var defenseStrength = ClampCombatStrength(Math.Max(1, defenders[defenderIndex].Strength +
                defenders[defenderIndex].GetTerrainCombatModifier(targetTile)) + defenderModifier);
            var duelWin = EstimateDuelWinProbability(attackStrength, defenseStrength);

            var estimate = (duelWin * EstimateStackWinProbability(
                    attackers,
                    defenders,
                    targetTile,
                    attackerModifier,
                    defenderModifier,
                    attackerIndex,
                    defenderIndex + 1,
                    probabilityCache)) +
                ((1.0 - duelWin) * EstimateStackWinProbability(
                    attackers,
                    defenders,
                    targetTile,
                    attackerModifier,
                    defenderModifier,
                    attackerIndex + 1,
                    defenderIndex,
                    probabilityCache));
            probabilityCache[attackerIndex, defenderIndex] = estimate;
            return estimate;
        }

        public static double EstimateDuelWinProbability(int attackStrength, int defenseStrength)
        {
            attackStrength = ClampCombatStrength(attackStrength);
            defenseStrength = ClampCombatStrength(defenseStrength);
            var attackerHitProbability = (1.0 - (defenseStrength / 10.0)) * (attackStrength / 10.0);
            var defenderHitProbability = (defenseStrength / 10.0) * (1.0 - (attackStrength / 10.0));
            var hitProbability = attackerHitProbability + defenderHitProbability;

            if (hitProbability <= 0.0)
            {
                return 0.5;
            }

            var attackerScoresHit = attackerHitProbability / hitProbability;
            return Math.Pow(attackerScoresHit, 2) * (3.0 - (2.0 * attackerScoresHit));
        }

        private static int ClampCombatStrength(int strength)
        {
            return Math.Min(Army.MaxStrength, Math.Max(0, strength));
        }
    }

    public class CombatEstimate
    {
        public static readonly CombatEstimate NoAttack = new CombatEstimate(0.0, 0, 0);

        public CombatEstimate(double winProbability, int attackerCount, int defenderCount)
        {
            this.WinProbability = winProbability;
            this.AttackerCount = attackerCount;
            this.DefenderCount = defenderCount;
        }

        public double WinProbability { get; }

        public int AttackerCount { get; }

        public int DefenderCount { get; }
    }
}
