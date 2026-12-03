using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NUnit.Framework;
using Wism.Client.Core;
using Wism.Client.MapObjects;

namespace Wism.Client.Test.Unit;

[TestFixture]
public sealed class TileCapacityAllocationTests
{
    [TestCase(0, 0, 8, true)]
    [TestCase(0, 0, 9, false)]
    [TestCase(3, 2, 3, true)]
    [TestCase(3, 2, 4, false)]
    [TestCase(7, 1, 1, false)]
    [TestCase(4, 4, 0, true)]
    [TestCase(1, 1, -1, true)]
    public void CapacityMatchesSnapshotAndPrunesEmptyLists(
        int stationaryCount, int visitingCount, int incoming, bool expected)
    {
        var stationary = Enumerable.Range(0, stationaryCount).Select(_ => new Army()).ToList();
        var visiting = Enumerable.Range(0, visitingCount).Select(_ => new Army()).ToList();
        var reference = new Tile { Armies = new List<Army>(stationary), VisitingArmies = new List<Army>(visiting) };
        var tile = new Tile { Armies = new List<Army>(stationary), VisitingArmies = new List<Army>(visiting) };

        var snapshotResult = reference.GetAllArmies().Count + incoming <= Army.MaxArmies;
        Assert.That(snapshotResult, Is.EqualTo(expected));
        Assert.That(tile.HasRoom(incoming), Is.EqualTo(snapshotResult));
        if (stationaryCount == 0) Assert.That(tile.Armies, Is.Null);
        else Assert.That(tile.Armies, Is.EqualTo(stationary));
        if (visitingCount == 0) Assert.That(tile.VisitingArmies, Is.Null);
        else Assert.That(tile.VisitingArmies, Is.EqualTo(visiting));
    }

    [Test]
    public void CapacityPrunesNullAndDeadResidentsWithoutChangingSurvivorOrder()
    {
        var first = new Army();
        var second = new Army();
        var visitor = new Army();
        var dead = new Army { IsDead = true };
        var stationary = new List<Army> { null, first, dead, second };
        var visiting = new List<Army> { dead, visitor, null };
        var tile = new Tile { Armies = stationary, VisitingArmies = visiting };

        Assert.That(tile.HasRoom(5), Is.True);
        Assert.That(tile.Armies, Is.SameAs(stationary));
        Assert.That(tile.VisitingArmies, Is.SameAs(visiting));
        Assert.That(tile.Armies, Is.EqualTo(new[] { first, second }));
        Assert.That(tile.VisitingArmies, Is.EqualTo(new[] { visitor }));
        Assert.That(tile.HasRoom(6), Is.False);

        tile.Armies = new List<Army> { null, dead };
        tile.VisitingArmies = new List<Army> { dead };
        Assert.That(tile.HasRoom(Army.MaxArmies), Is.True);
        Assert.That(tile.Armies, Is.Null);
        Assert.That(tile.VisitingArmies, Is.Null);
    }

    [Test]
    public void CapacityCountsDuplicateMembershipLikeSnapshot()
    {
        var army = new Army();
        var tile = new Tile
        {
            Armies = new List<Army> { army },
            VisitingArmies = new List<Army> { army }
        };
        Assert.That(tile.HasRoom(6), Is.True);
        Assert.That(tile.HasRoom(7), Is.False);
        Assert.That(tile.GetAllArmies(), Has.Count.EqualTo(2));
    }

    [Test, Category("PerformanceRegression")]
    public void CapacityAvoidsSnapshotAllocationWithAllocatingPositiveControl()
    {
        const int iterations = 2048;
        const int samples = 9;
        var tile = new Tile
        {
            Armies = new List<Army> { new Army(), new Army() },
            VisitingArmies = new List<Army> { new Army() }
        };
        Func<bool> capacity = () => tile.HasRoom(1);
        Func<bool> snapshot = () => tile.GetAllArmies().Count + 1 <= Army.MaxArmies;
        for (int i = 0; i < 256; i++) { capacity(); snapshot(); }

        var capacityTicks = new long[samples];
        var capacityBytes = new long[samples];
        var controlTicks = new long[samples];
        var controlBytes = new long[samples];
        for (int sample = 0; sample < samples; sample++)
        {
            // Alternating order limits systematic first/second-arm bias.
            if ((sample & 1) == 0)
            {
                Measure(capacity, iterations, out capacityTicks[sample], out capacityBytes[sample]);
                Measure(snapshot, iterations, out controlTicks[sample], out controlBytes[sample]);
            }
            else
            {
                Measure(snapshot, iterations, out controlTicks[sample], out controlBytes[sample]);
                Measure(capacity, iterations, out capacityTicks[sample], out capacityBytes[sample]);
            }
        }

        TestContext.Out.WriteLine("iterations={0}; stopwatchFrequency={1}; capacityTicks=[{2}]; capacityBytes=[{3}]; controlTicks=[{4}]; controlBytes=[{5}]",
            iterations, Stopwatch.Frequency, string.Join(",", capacityTicks), string.Join(",", capacityBytes),
            string.Join(",", controlTicks), string.Join(",", controlBytes));
        TestContext.Out.WriteLine("capacity median/p95/max ms={0}; bytes={1}; control median/p95/max ms={2}; bytes={3}",
            Summary(capacityTicks.Select(t => t * 1000d / Stopwatch.Frequency).ToArray()),
            Summary(capacityBytes.Select(b => (double)b).ToArray()),
            Summary(controlTicks.Select(t => t * 1000d / Stopwatch.Frequency).ToArray()),
            Summary(controlBytes.Select(b => (double)b).ToArray()));
        Assert.That(controlBytes.Min(), Is.GreaterThan(32L * iterations),
            "The explicit snapshot positive control must allocate enough to detect the regression.");
        Assert.That(capacityBytes.Max(), Is.LessThan(controlBytes.Min() / 4),
            "Capacity checks must not allocate a fresh combined army list per call.");
    }

    private static void Measure(Func<bool> operation, int iterations, out long ticks, out long bytes)
    {
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var started = Stopwatch.GetTimestamp();
        var successes = 0;
        for (int i = 0; i < iterations; i++) if (operation()) successes++;
        ticks = Stopwatch.GetTimestamp() - started;
        bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Assert.That(successes, Is.EqualTo(iterations));
    }

    private static string Summary(double[] values)
    {
        Array.Sort(values);
        return $"{values[values.Length / 2]:0.###}/{values[(int)Math.Ceiling(values.Length * .95) - 1]:0.###}/{values[values.Length - 1]:0.###}";
    }
}
