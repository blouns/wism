using System;
using System.Globalization;
using System.Text;

namespace Assets.Scripts.Telemetry
{
    // Update-to-Update wall-clock gaps, not CPU/GPU work or input latency.
    public sealed class AutoplayFrameGapSummary
    {
        public const double WarmupSeconds = 10;
        private static readonly double[] UpperMs = { 16, 33, 50, 100, 250, 1000 };
        private readonly long[] bins = new long[7];
        private bool hasPrevious;
        private double previous;
        public long Count { get; private set; }
        public long Rejected { get; private set; }
        public double MaxMs { get; private set; }

        public void ObserveElapsed(double seconds)
        {
            if (!Finite(seconds) || seconds < 0 || (hasPrevious && seconds < previous))
            {
                Rejected++;
                return;
            }
            double start = previous;
            bool hadPrevious = hasPrevious;
            previous = seconds;
            hasPrevious = true;
            // Discard the whole warmup-crossing interval; never invent a partial frame.
            if (!hadPrevious || start < WarmupSeconds) return;
            double ms = (seconds - start) * 1000;
            if (!Finite(ms)) { Rejected++; return; }
            bins[BucketIndex(ms)]++;
            Count++;
            if (ms > MaxMs) MaxMs = ms;
        }

        public static int BucketIndex(double milliseconds)
        {
            if (!Finite(milliseconds) || milliseconds < 0)
                throw new ArgumentOutOfRangeException(nameof(milliseconds));
            for (int i = 0; i < UpperMs.Length; i++)
                if (milliseconds <= UpperMs[i]) return i;
            return UpperMs.Length;
        }

        public long BinCount(int index) => bins[index];

        // Nearest-rank bucket upper bound, NOT an interpolated/exact percentile.
        // null = no samples; +Infinity = rank falls in the unbounded >1000ms bin.
        public double? PercentileUpperMs(int percentile)
        {
            if (percentile < 1 || percentile > 100)
                throw new ArgumentOutOfRangeException(nameof(percentile));
            if (Count == 0) return null;
            long rank = (Count / 100) * percentile + ((Count % 100) * percentile + 99) / 100;
            long cumulative = 0;
            for (int i = 0; i < bins.Length; i++)
            {
                cumulative += bins[i];
                if (cumulative >= rank) return i < UpperMs.Length ? UpperMs[i] : double.PositiveInfinity;
            }
            throw new InvalidOperationException("Frame-gap histogram count mismatch.");
        }

        public string ToLogSuffix()
        {
            var text = new StringBuilder(" frameGapV1=warmupSeconds:10,count:");
            text.Append(Count.ToString(CultureInfo.InvariantCulture));
            text.Append(",maxMs:").Append(Count == 0 ? "none" : MaxMs.ToString("F3", CultureInfo.InvariantCulture));
            text.Append(",p50UpperMs:").Append(FormatPercentile(50));
            text.Append(",p95UpperMs:").Append(FormatPercentile(95));
            text.Append(",p99UpperMs:").Append(FormatPercentile(99));
            text.Append(",bins:");
            for (int i = 0; i < bins.Length; i++)
            {
                if (i > 0) text.Append('/');
                text.Append(bins[i].ToString(CultureInfo.InvariantCulture));
            }
            text.Append(",rejected:").Append(Rejected.ToString(CultureInfo.InvariantCulture));
            return text.ToString();
        }

        private string FormatPercentile(int percentile)
        {
            var value = PercentileUpperMs(percentile);
            if (!value.HasValue) return "none";
            return double.IsPositiveInfinity(value.Value) ? "gt1000" : value.Value.ToString(CultureInfo.InvariantCulture);
        }

        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
