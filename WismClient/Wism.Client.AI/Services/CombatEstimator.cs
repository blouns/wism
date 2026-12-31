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
            public int[] Strengths;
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
                side = new DefenderSide { Ordered = defenders.ToArray(), Strengths = new int[defenders.Count] };
                if (defenders.Count > 0)
                {
                    FillStrengths(defenders, targetTile, ForceCombatModifier.Defense(defenders, targetTile), side.Strengths);
                }

                cache.Add((targetTile, attackerClan), side);
            }

            if (side.Ordered.Length == 0)
            {
                return EmptyDefenseEstimate(attackers, targetTile, attackerClan);
            }

            orderedAttackers.AddRange(attackers);
            orderedAttackers.Sort(new ByArmyBattleOrder(targetTile));
            var attackerModifier = ForceCombatModifier.Attack(orderedAttackers, targetTile);
            return Estimate(orderedAttackers, side.Strengths, side.Ordered.Length, targetTile, attackerModifier);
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

        // Compare the complete garrison before sending a small force out from home.
        internal static double? SortieOdds(List<Army> attackers, City city)
        {
            var defenders = city.MusterArmies();
            if (defenders.Count <= 1) return SingleGuardOdds(attackers, city);
            if (attackers.Count == 0 || attackers[0].Tile.City?.Player != attackers[0].Player ||
                defenders.Any(a => a.Clan != city.Clan)) return null;

            var ordered = new List<Army>(attackers);
            var order = new ByArmyBattleOrder(city.Tile);
            ordered.Sort(order);
            defenders.Sort(order);
            return Estimate(ordered, defenders, city.Tile,
                ForceCombatModifier.Attack(ordered, city.Tile),
                ForceCombatModifier.Defense(defenders, city.Tile) + city.GetCombatDefenseBonus()).WinProbability;
        }

        internal static double? SingleGuardOdds(List<Army> attackers, City city)
        {
            var defenders = city.MusterArmies();
            if (attackers.Count == 0 || defenders.Count != 1 || defenders[0].Clan != city.Clan)
                return null;

            return Estimate(attackers, defenders, city.Tile,
                ForceCombatModifier.Attack(attackers, city.Tile),
                ForceCombatModifier.Defense(defenders, city.Tile) + city.GetCombatDefenseBonus()).WinProbability;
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
            var defenderCount = orderedDefenders.Count;
            var defenseStrengths = defenseScratch;
            if (defenseStrengths == null || defenseStrengths.Length < defenderCount)
            {
                defenseStrengths = defenseScratch = new int[Math.Max(16, defenderCount)];
            }

            FillStrengths(orderedDefenders, targetTile, defenderModifier, defenseStrengths);
            return Estimate(orderedAttackers, defenseStrengths, defenderCount, targetTile, attackerModifier);
        }

        private static CombatEstimate Estimate(List<Army> orderedAttackers, int[] defenseStrengths, int defenderCount,
            Tile targetTile, int attackerModifier)
        {
            var attackerCount = orderedAttackers.Count;
            var attackStrengths = attackScratch;
            if (attackStrengths == null || attackStrengths.Length < attackerCount)
            {
                attackStrengths = attackScratch = new int[Math.Max(16, attackerCount)];
            }

            FillStrengths(orderedAttackers, targetTile, attackerModifier, attackStrengths);
            var winProbability = EstimateStackWinProbability(attackStrengths, attackerCount, defenseStrengths, defenderCount);
            return new CombatEstimate(winProbability, attackerCount, defenderCount);
        }

        // Each army's clamped duel strength depends only on the army, the tile and its side's modifier.
        private static void FillStrengths(IReadOnlyList<Army> armies, Tile targetTile, int sideModifier, int[] strengths)
        {
            for (var i = 0; i < armies.Count; i++)
            {
                strengths[i] = ClampCombatStrength(Math.Max(1, armies[i].Strength +
                    armies[i].GetTerrainCombatModifier(targetTile)) + sideModifier);
            }
        }

        // P(a, d) = win(a, d) * P(a, d + 1) + (1 - win(a, d)) * P(a + 1, d), with P(a, D) = 1 and
        // P(A, d) = 0 for d < D. Every cell is reachable from (0, 0), so filling the table bottom-up
        // evaluates exactly the expressions the memoized recursion did, with identical operands.
        private static double EstimateStackWinProbability(int[] attackStrengths, int attackerCount,
            int[] defenseStrengths, int defenderCount)
        {
            if (defenderCount == 0) return 1.0;
            if (attackerCount == 0) return 0.0;

            var row = rowScratch;
            if (row == null || row.Length < defenderCount + 1)
            {
                row = rowScratch = new double[Math.Max(16, defenderCount + 1)];
            }

            for (var d = 0; d < defenderCount; d++) row[d] = 0.0;
            row[defenderCount] = 1.0;
            for (var a = attackerCount - 1; a >= 0; a--)
            {
                var attackStrength = attackStrengths[a];
                for (var d = defenderCount - 1; d >= 0; d--)
                {
                    var duelWin = DuelWinTable[(attackStrength * (Army.MaxStrength + 1)) + defenseStrengths[d]];
                    row[d] = (duelWin * row[d + 1]) + ((1.0 - duelWin) * row[d]);
                }
            }

            return row[0];
        }

        [ThreadStatic] private static int[] attackScratch;
        [ThreadStatic] private static int[] defenseScratch;
        [ThreadStatic] private static double[] rowScratch;

        // Duel strengths are clamped to [0, MaxStrength], so every duel probability is precomputed.
        private static readonly double[] DuelWinTable = BuildDuelWinTable();

        private static double[] BuildDuelWinTable()
        {
            var table = new double[(Army.MaxStrength + 1) * (Army.MaxStrength + 1)];
            for (var a = 0; a <= Army.MaxStrength; a++)
                for (var d = 0; d <= Army.MaxStrength; d++)
                    table[(a * (Army.MaxStrength + 1)) + d] = EstimateDuelWinProbability(a, d);
            return table;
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
