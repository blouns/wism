using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Wism.Client.Core;
using Wism.Client.Diagnostics;
using Stopwatch = System.Diagnostics.Stopwatch;

// Bounded in-memory evidence; no production recorder, output worker or network.
public sealed class NativeAiResponsivenessRecorder
{
    public const int RawLimit = 3 * 1024 * 1024;
    public readonly StringBuilder Raw = new StringBuilder();
    public readonly Dictionary<string, List<double>> Metrics = new Dictionary<string, List<double>>();
    public readonly Stopwatch Wall = new Stopwatch();
    public bool Full;
    public long DroppedRows, IgnoredScopes, FixedTicks, Plans, Commands, EndTurns, StartTurns;
    public string StopReason;
    public double PlanFirst = double.PositiveInfinity, PlanLast;
    public int PlanScopes, WholePlansThisTick;
    public long WholePlans;
    public double WholePlanMs;
    public string WholePlanClan;
    public int WholePlanTurn;
    private long loggingCalls;
    private double loggingMs, loggingMaxMs;
    private string planClan;
    private int planTurn;
    private int rawBytes;
    private readonly JsonSerializerSettings json = new JsonSerializerSettings {
        StringEscapeHandling = StringEscapeHandling.EscapeNonAscii
    };

    public double Now => Wall.Elapsed.TotalMilliseconds;
    public static double Ms(long ticks) => ticks * 1000d / Stopwatch.Frequency;
    public static double Rounded(double value) => Math.Round(value, 3);

    public bool Row(params object[] row)
    {
        if (Full) { DroppedRows++; return false; }
        var line = JsonConvert.SerializeObject(row, Formatting.None, json) + "\n";
        var bytes = Encoding.UTF8.GetByteCount(line);
        if (rawBytes + bytes > RawLimit) { Full = true; DroppedRows++; return false; }
        rawBytes += bytes;
        Raw.Append(line);
        return true;
    }

    public void Metric(string name, double value)
    {
        if (Full) return;
        if (!Metrics.TryGetValue(name, out var values))
        {
            if (Metrics.Count >= 128) { Full = true; return; }
            Metrics.Add(name, values = new List<double>());
        }
        // Row budget normally bounds this earlier. Never retain unlimited samples.
        if (values.Count >= 100000) { Full = true; return; }
        values.Add(value);
    }

    public void Scope(PerformanceSample sample)
    {
        var name = sample.Name ?? "";
        if (name == "ai-plan-total")
        {
            if (!sample.DurationMs.HasValue || double.IsNaN(sample.DurationMs.Value) ||
                double.IsInfinity(sample.DurationMs.Value) || sample.DurationMs.Value < 0)
                throw new InvalidOperationException("Invalid whole-plan sample");
            WholePlansThisTick++; WholePlans++;
            WholePlanMs = sample.DurationMs.Value;
            WholePlanClan = Game.Current.GetCurrentPlayer().Clan.ShortName;
            WholePlanTurn = Game.Current.GetCurrentPlayer().Turn;
            // Unrounded duration; this is the whole controller scope, not the nested span.
            if (Row("ai-plan-total", Now, FixedTicks + 1, WholePlans, WholePlanClan, WholePlanTurn, WholePlanMs))
                Metric("ai-plan-total", WholePlanMs);
            return;
        }
        if (name == "logging" && sample.DurationMs.HasValue)
        {
            loggingCalls++;
            loggingMs += sample.DurationMs.Value;
            loggingMaxMs = Math.Max(loggingMaxMs, sample.DurationMs.Value);
            return;
        }
        if (!(name == "spatial-advisor-update" || name.StartsWith("strategic-", StringComparison.Ordinal) ||
            name.StartsWith("turn-module-", StringComparison.Ordinal) ||
            name.StartsWith("tactical-bid-", StringComparison.Ordinal) ||
            name.StartsWith("accepted-bid-", StringComparison.Ordinal)))
        { IgnoredScopes++; return; }
        if (!sample.DurationMs.HasValue) return;
        if (PlanScopes == 0)
        {
            var player = Game.Current.GetCurrentPlayer();
            planClan = player.Clan.ShortName;
            planTurn = player.Turn;
        }
        double duration = sample.DurationMs.Value;
        PlanFirst = Math.Min(PlanFirst, Ms(sample.Timestamp));
        PlanLast = Math.Max(PlanLast, Ms(sample.Timestamp) + duration);
        PlanScopes++;
        if (Row("scope", Rounded(Now), FixedTicks + 1, name, Rounded(duration),
            sample.ExclusiveMs.HasValue ? (object)Rounded(sample.ExclusiveMs.Value) : null))
        {
            Metric(name + ":inclusive", duration);
            if (sample.ExclusiveMs.HasValue) Metric(name + ":exclusive", sample.ExclusiveMs.Value);
        }
    }

    public void FinishPlan(PerformanceProbe probe, int completedCommandId)
    {
        if (loggingCalls > 0 && Row("logging-tick", Rounded(Now), FixedTicks, loggingCalls,
            Rounded(loggingMs), Rounded(loggingMaxMs)))
        {
            Metric("information-logging-total-per-native-tick", loggingMs);
            Metric("information-logging-worst-call-per-native-tick", loggingMaxMs);
        }
        loggingCalls = 0;
        loggingMs = loggingMaxMs = 0;
        if (PlanScopes > 0)
        {
            Plans++;
            var span = PlanLast - PlanFirst;
            if (Row("plan-span-lower-bound", Rounded(Now), FixedTicks, Plans, completedCommandId,
                planClan, planTurn, PlanScopes, Rounded(span), probe.PathQueries, probe.ExpandedNodes, probe.GraphCells))
                Metric("instrumented-plan-span-lower-bound", span);
        }
        WholePlansThisTick = 0;
        WholePlanMs = 0;
        PlanFirst = double.PositiveInfinity;
        PlanLast = 0;
        PlanScopes = 0;
        probe.ResetPaths();
    }

    public JObject Summaries()
    {
        var result = new JObject();
        foreach (var entry in Metrics.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var sorted = entry.Value.OrderBy(value => value).ToArray();
            result[entry.Key] = new JObject {
                ["Count"] = sorted.Length,
                ["TotalMs"] = Rounded(sorted.Sum()),
                ["P95Ms"] = sorted.Length == 0 ? 0 : Rounded(sorted[(int)Math.Ceiling(sorted.Length * .95) - 1]),
                ["MaxMs"] = sorted.Length == 0 ? 0 : Rounded(sorted[sorted.Length - 1]),
                ["Over100Ms"] = sorted.Count(value => value > 100),
                ["Over250Ms"] = sorted.Count(value => value > 250)
            };
        }
        return result;
    }
}
