using System;
using System.Collections.Generic;
using System.Linq;
using Assets.Scripts.Managers;

internal enum UiAckVerdict
{
    Pass,
    Fail,
    Unresolved
}

// One scheduled due request. A null AcknowledgedMs is still pending at analysis time;
// its latency is right-censored at (analysis time - due), a lower bound, never dropped.
internal sealed class UiAckRequest
{
    internal UiAckRequest(double dueMs, double? queuedMs, double? acknowledgedMs)
    {
        if (double.IsNaN(dueMs) || double.IsInfinity(dueMs) || dueMs < 0)
            throw new ArgumentOutOfRangeException(nameof(dueMs));
        if (queuedMs.HasValue && queuedMs.Value < dueMs)
            throw new ArgumentException("A request cannot be queued before it is due.", nameof(queuedMs));
        if (acknowledgedMs.HasValue && (!queuedMs.HasValue || acknowledgedMs.Value < queuedMs.Value))
            throw new ArgumentException("Only a queued request can be acknowledged, and not before queueing.", nameof(acknowledgedMs));
        DueMs = dueMs;
        QueuedMs = queuedMs;
        AcknowledgedMs = acknowledgedMs;
    }

    internal double DueMs { get; }
    internal double? QueuedMs { get; }
    internal double? AcknowledgedMs { get; }
    internal bool Pending => !AcknowledgedMs.HasValue;
}

internal sealed class UiAckAnalysis
{
    internal UiAckVerdict Verdict { get; set; }
    internal string Reason { get; set; }
    internal int Due { get; set; }
    internal int Acknowledged { get; set; }
    internal int PendingQueued { get; set; }
    internal int NeverQueued { get; set; }
    internal double? CensoredDeadlineP95Ms { get; set; }
    internal double? CompletedOnlyDeadlineP95Ms { get; set; }
    internal double? CompletedOnlyQueueToAckP95Ms { get; set; }
    internal double? MaxPendingLowerBoundMs { get; set; }
}

// Pure acceptance analysis for the scripted UI acknowledgment probe. No Unity runtime state.
internal static class NativeUiAckAnalysis
{
    internal const double TargetP95Ms = 150;
    internal const int MinimumDue = 10;

    // Game and AITurn are the expected nonmodal states of the all-AI native fixture.
    // Pickers, WaitForKey, UI and any open game menu/campaign presentation are modal.
    internal static string NonmodalViolation(InputMode mode, string openDialog)
    {
        if (openDialog != null) return "OpenDialog." + openDialog;
        return mode == InputMode.Game || mode == InputMode.AITurn ? null : "InputMode." + mode;
    }

    // Every cadence deadline at or before analysis time is a due request, including those
    // that were never queued because an earlier request was still pending.
    internal static IReadOnlyList<UiAckRequest> WithNeverQueued(
        IReadOnlyList<UiAckRequest> queued, double intervalMs, double analysisMs)
    {
        if (queued == null) throw new ArgumentNullException(nameof(queued));
        if (!(intervalMs > 0)) throw new ArgumentOutOfRangeException(nameof(intervalMs));
        var all = new List<UiAckRequest>(queued);
        for (var i = 0; i < queued.Count; i++)
        {
            if (queued[i].DueMs != intervalMs * (i + 1) || !queued[i].QueuedMs.HasValue)
                throw new ArgumentException("Queued requests must be the consecutive cadence deadlines.", nameof(queued));
        }
        for (var k = queued.Count + 1; intervalMs * k <= analysisMs; k++)
            all.Add(new UiAckRequest(intervalMs * k, null, null));
        return all;
    }

    // Conservative rule: censored values use their lower bound. Pass requires every due request
    // acknowledged, at least minimumDue requests, no probe error and p95 <= target. If the
    // lower bounds alone already put p95 above target the result is Fail; otherwise any pending
    // request leaves the target Unresolved. There is no "at most one missing" allowance.
    internal static UiAckAnalysis Analyze(IReadOnlyList<UiAckRequest> requests, double analysisMs,
        string probeError = null, double targetMs = TargetP95Ms, int minimumDue = MinimumDue)
    {
        if (requests == null) throw new ArgumentNullException(nameof(requests));
        if (double.IsNaN(analysisMs) || double.IsInfinity(analysisMs))
            throw new ArgumentOutOfRangeException(nameof(analysisMs));
        if (requests.Any(request => request.DueMs > analysisMs ||
            (request.AcknowledgedMs.HasValue && request.AcknowledgedMs.Value > analysisMs)))
            throw new ArgumentException("Requests must be due and resolved no later than analysis time.", nameof(requests));
        var completed = requests.Where(request => !request.Pending).ToArray();
        var pending = requests.Where(request => request.Pending).ToArray();
        var result = new UiAckAnalysis
        {
            Due = requests.Count,
            Acknowledged = completed.Length,
            PendingQueued = pending.Count(request => request.QueuedMs.HasValue),
            NeverQueued = pending.Count(request => !request.QueuedMs.HasValue),
            CensoredDeadlineP95Ms = P95(requests.Select(request =>
                (request.AcknowledgedMs ?? analysisMs) - request.DueMs)),
            CompletedOnlyDeadlineP95Ms = P95(completed.Select(request => request.AcknowledgedMs.Value - request.DueMs)),
            CompletedOnlyQueueToAckP95Ms = P95(completed.Select(request =>
                request.AcknowledgedMs.Value - request.QueuedMs.Value)),
            MaxPendingLowerBoundMs = pending.Length == 0 ? (double?)null
                : pending.Max(request => analysisMs - request.DueMs)
        };
        if (probeError != null)
            return Verdict(result, UiAckVerdict.Unresolved, "ProbeError: " + probeError);
        if (requests.Count == 0)
            return Verdict(result, UiAckVerdict.Unresolved, "NoDueRequests");
        if (result.CensoredDeadlineP95Ms.Value > targetMs)
            return Verdict(result, UiAckVerdict.Fail, pending.Length == 0 ? "P95AboveTarget"
                : "PendingLowerBoundsAlreadyPlaceP95AboveTarget");
        if (pending.Length > 0)
            return Verdict(result, UiAckVerdict.Unresolved, "PendingRequestsCensored");
        if (requests.Count < minimumDue)
            return Verdict(result, UiAckVerdict.Unresolved, "InsufficientDueRequests");
        return Verdict(result, UiAckVerdict.Pass, "AllDueAcknowledgedP95WithinTarget");
    }

    // Nearest-rank p95.
    internal static double? P95(IEnumerable<double> values)
    {
        var ordered = values.OrderBy(value => value).ToArray();
        return ordered.Length == 0 ? (double?)null : ordered[(int)Math.Ceiling(ordered.Length * .95) - 1];
    }

    private static UiAckAnalysis Verdict(UiAckAnalysis result, UiAckVerdict verdict, string reason)
    {
        result.Verdict = verdict;
        result.Reason = reason;
        return result;
    }
}
