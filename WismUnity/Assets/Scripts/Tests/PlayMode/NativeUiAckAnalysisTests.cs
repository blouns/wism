using System.Collections.Generic;
using System.Linq;
using Assets.Scripts.Managers;
using NUnit.Framework;

// Pure analysis tests: no scene, EventSystem or Unity runtime state.
public sealed class NativeUiAckAnalysisTests
{
    private const double Interval = NativeAiUiAckProbe.IntervalMs;

    private static List<UiAckRequest> Completed(int count, double latencyMs)
        => Enumerable.Range(1, count)
            .Select(k => new UiAckRequest(Interval * k, Interval * k, Interval * k + latencyMs)).ToList();

    [Test]
    public void AllCompletedUnderTarget_Passes()
    {
        var requests = Completed(20, 40);
        var analysis = NativeUiAckAnalysis.Analyze(requests, Interval * 20 + 100);
        Assert.That(analysis.Verdict, Is.EqualTo(UiAckVerdict.Pass));
        Assert.That(analysis.CensoredDeadlineP95Ms, Is.EqualTo(40));
        Assert.That(analysis.Due, Is.EqualTo(20));
    }

    [Test]
    public void FinalSamplePending_IsUnresolvedNotPass()
    {
        var requests = Completed(19, 40);
        requests.Add(new UiAckRequest(Interval * 20, Interval * 20, null));
        var analysis = NativeUiAckAnalysis.Analyze(requests, Interval * 20 + 10);
        Assert.That(analysis.CompletedOnlyDeadlineP95Ms, Is.EqualTo(40), "Completed-only p95 would hide the pending sample.");
        Assert.That(analysis.PendingQueued, Is.EqualTo(1));
        Assert.That(analysis.MaxPendingLowerBoundMs, Is.EqualTo(10));
        Assert.That(analysis.Verdict, Is.EqualTo(UiAckVerdict.Unresolved));
    }

    [Test]
    public void PendingWithHugeAge_Fails()
    {
        var requests = Completed(10, 40);
        requests.Add(new UiAckRequest(Interval * 11, Interval * 11, null));
        var analysis = NativeUiAckAnalysis.Analyze(requests, Interval * 11 + 5000);
        Assert.That(analysis.CensoredDeadlineP95Ms, Is.EqualTo(5000));
        Assert.That(analysis.Verdict, Is.EqualTo(UiAckVerdict.Fail));
    }

    [Test]
    public void CompletedP95OverTarget_Fails()
    {
        var requests = Completed(18, 40);
        requests.Add(new UiAckRequest(Interval * 19, Interval * 19, Interval * 19 + 400));
        requests.Add(new UiAckRequest(Interval * 20, Interval * 20, Interval * 20 + 400));
        var analysis = NativeUiAckAnalysis.Analyze(requests, Interval * 20 + 500);
        Assert.That(analysis.CensoredDeadlineP95Ms, Is.EqualTo(400));
        Assert.That(analysis.Verdict, Is.EqualTo(UiAckVerdict.Fail));
    }

    [Test]
    public void NeverQueuedDueDeadlines_AreRetainedAndUnresolved()
    {
        var queued = Completed(10, 40);
        queued.Add(new UiAckRequest(Interval * 11, Interval * 11, null));
        var requests = NativeUiAckAnalysis.WithNeverQueued(queued, Interval, Interval * 13 + 20);
        var analysis = NativeUiAckAnalysis.Analyze(requests, Interval * 13 + 20);
        Assert.That(analysis.Due, Is.EqualTo(13));
        Assert.That(analysis.PendingQueued, Is.EqualTo(1));
        Assert.That(analysis.NeverQueued, Is.EqualTo(2));
        Assert.That(analysis.Verdict, Is.Not.EqualTo(UiAckVerdict.Pass));
    }

    [Test]
    public void ProbeErrorOrTooFewDue_NeverPass()
    {
        Assert.That(NativeUiAckAnalysis.Analyze(Completed(20, 40), Interval * 20 + 100, "modal").Verdict,
            Is.EqualTo(UiAckVerdict.Unresolved));
        Assert.That(NativeUiAckAnalysis.Analyze(Completed(9, 40), Interval * 9 + 100).Verdict,
            Is.EqualTo(UiAckVerdict.Unresolved));
    }

    [Test]
    public void OnlyGameAndAiTurnAreNonmodal()
    {
        foreach (InputMode mode in System.Enum.GetValues(typeof(InputMode)))
        {
            var accepted = NativeUiAckAnalysis.NonmodalViolation(mode, null) == null;
            Assert.That(accepted, Is.EqualTo(mode == InputMode.Game || mode == InputMode.AITurn), mode.ToString());
        }
        Assert.That(NativeUiAckAnalysis.NonmodalViolation(InputMode.AITurn, "GameMenu"), Is.EqualTo("OpenDialog.GameMenu"));
    }
}
