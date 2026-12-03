using System;
using System.Globalization;
using System.Text.RegularExpressions;
using Assets.Scripts.Telemetry;
using NUnit.Framework;

public sealed class AutoplayFrameGapSummaryTests
{
    [TestCase(0d, 0)]
    [TestCase(16d, 0)]
    [TestCase(16.001d, 1)]
    [TestCase(33d, 1)]
    [TestCase(33.001d, 2)]
    [TestCase(50d, 2)]
    [TestCase(50.001d, 3)]
    [TestCase(100d, 3)]
    [TestCase(100.001d, 4)]
    [TestCase(250d, 4)]
    [TestCase(250.001d, 5)]
    [TestCase(1000d, 5)]
    [TestCase(1000.001d, 6)]
    public void InclusiveUpperBoundBins(double ms, int bin)
        => Assert.That(AutoplayFrameGapSummary.BucketIndex(ms), Is.EqualTo(bin));

    [Test]
    public void WarmupCrossingIntervalIsExcludedWhole()
    {
        var s = new AutoplayFrameGapSummary();
        s.ObserveElapsed(0); s.ObserveElapsed(9); s.ObserveElapsed(11);
        Assert.That(s.Count, Is.Zero);
        s.ObserveElapsed(11.125);
        Assert.That(s.Count, Is.EqualTo(1));
        Assert.That(s.MaxMs, Is.EqualTo(125));
        Assert.That(s.BinCount(4), Is.EqualTo(1));
    }

    [Test]
    public void IntervalStartingAtWarmupBoundaryIsIncluded()
    {
        var s = new AutoplayFrameGapSummary();
        s.ObserveElapsed(10); s.ObserveElapsed(10.015625);
        Assert.That(s.Count, Is.EqualTo(1));
        Assert.That(s.MaxMs, Is.EqualTo(15.625));
        Assert.That(s.BinCount(0), Is.EqualTo(1));
    }

    [Test]
    public void EmptySummaryDoesNotClaimZeroLatency()
    {
        var s = new AutoplayFrameGapSummary();
        Assert.That(s.PercentileUpperMs(95), Is.Null);
        Assert.That(s.ToLogSuffix(), Does.Contain("count:0,maxMs:none,p50UpperMs:none"));
    }

    [Test]
    public void NearestRankPercentilesAndOverflowAreBucketBounds()
    {
        var s = new AutoplayFrameGapSummary();
        double now = 10;
        s.ObserveElapsed(now);
        // Binary-exact seconds avoid introducing boundary-rounding noise in this test.
        for (int i = 0; i < 95; i++) { now += 0.015625; s.ObserveElapsed(now); }
        for (int i = 0; i < 4; i++) { now += 0.125; s.ObserveElapsed(now); }
        now += 2; s.ObserveElapsed(now);
        Assert.That(s.Count, Is.EqualTo(100));
        Assert.That(s.PercentileUpperMs(50), Is.EqualTo(16));
        Assert.That(s.PercentileUpperMs(95), Is.EqualTo(16));
        Assert.That(s.PercentileUpperMs(99), Is.EqualTo(250));
        Assert.That(s.PercentileUpperMs(100), Is.EqualTo(double.PositiveInfinity));
        Assert.That(s.MaxMs, Is.EqualTo(2000));
        long total = 0;
        for (int i = 0; i < 7; i++) total += s.BinCount(i);
        Assert.That(total, Is.EqualTo(s.Count));
        var overflowOnly = new AutoplayFrameGapSummary();
        overflowOnly.ObserveElapsed(10); overflowOnly.ObserveElapsed(12);
        Assert.That(overflowOnly.ToLogSuffix(), Does.Contain("p95UpperMs:gt1000"));
    }

    [Test]
    public void SmallSamplePercentileUsesCeilingRank()
    {
        var s = new AutoplayFrameGapSummary();
        s.ObserveElapsed(10); s.ObserveElapsed(10.015625); s.ObserveElapsed(10.140625);
        Assert.That(s.PercentileUpperMs(50), Is.EqualTo(16));
        Assert.That(s.PercentileUpperMs(95), Is.EqualTo(250));
        Assert.Throws<ArgumentOutOfRangeException>(() => s.PercentileUpperMs(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => s.PercentileUpperMs(101));
    }

    [Test]
    public void InvalidAndBackwardObservationsDoNotPoisonLastValidTimestamp()
    {
        var s = new AutoplayFrameGapSummary();
        s.ObserveElapsed(10);
        foreach (double invalid in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity, -1d, 9d })
            s.ObserveElapsed(invalid);
        s.ObserveElapsed(10.125);
        Assert.That(s.Rejected, Is.EqualTo(5));
        Assert.That(s.Count, Is.EqualTo(1));
        Assert.That(s.MaxMs, Is.EqualTo(125));
        Assert.Throws<ArgumentOutOfRangeException>(() => AutoplayFrameGapSummary.BucketIndex(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => AutoplayFrameGapSummary.BucketIndex(-1));
    }

    [Test]
    public void RepeatedSummaryIsCumulativeInvariantAndDoesNotMutateCounts()
    {
        var old = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var s = new AutoplayFrameGapSummary();
            s.ObserveElapsed(10); s.ObserveElapsed(10.015625);
            string first = s.ToLogSuffix();
            Assert.That(first, Does.Contain("maxMs:15.625"));
            Assert.That(s.ToLogSuffix(), Is.EqualTo(first));
            s.ObserveElapsed(10.140625);
            Assert.That(s.Count, Is.EqualTo(2));
            Assert.That(s.ToLogSuffix(), Does.Contain("bins:1/0/0/0/1/0/0"));
        }
        finally { CultureInfo.CurrentCulture = old; }
    }

    [Test]
    public void SmokeReaderSuffixKeepsLegacyProgressGroupsUnchanged()
    {
        const string pattern = @"^Autonomous playtest progress: phase=(initial|minute|final) elapsedSeconds=([0-9]+\.[0-9]+) state=(\w+) turns=(.+?)(?: frameGapV1=(\S+))?$";
        foreach (string phase in new[] { "initial", "minute", "final" })
        {
            string line = "Autonomous playtest progress: phase=" + phase + " elapsedSeconds=60.000 state=Ready turns=Sirians:4,LordBane:3";
            foreach (string suffix in new[] { "", new AutoplayFrameGapSummary().ToLogSuffix() })
            {
                var match = Regex.Match(line + suffix, pattern);
                Assert.That(match.Success, Is.True);
                Assert.That(match.Groups[1].Value, Is.EqualTo(phase));
                Assert.That(match.Groups[2].Value, Is.EqualTo("60.000"));
                Assert.That(match.Groups[3].Value, Is.EqualTo("Ready"));
                Assert.That(match.Groups[4].Value, Is.EqualTo("Sirians:4,LordBane:3"));
            }
        }
    }
}
