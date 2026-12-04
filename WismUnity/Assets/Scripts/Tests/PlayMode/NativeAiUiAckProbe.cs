using System;
using System.Collections.Generic;
using System.Linq;
using Assets.Scripts.Managers;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.UI;
using Object = UnityEngine.Object;
using Stopwatch = System.Diagnostics.Stopwatch;

// Test-only scripted UI probe. Deadlines advance on wall time, not successful frames,
// so main-thread stalls cannot disappear by delaying when the test queues input.
// Every due deadline is retained; unacknowledged ones are reported as censored lower bounds.
internal sealed class NativeAiUiAckProbe : IDisposable
{
    internal const double IntervalMs = 500;
    private const int MaximumQueued = 600;
    private readonly Mouse mouse;
    private readonly Func<InputMode> inputMode;
    private readonly Func<string> openDialog;
    private readonly GameObject overlay;
    private readonly RectTransform target;
    private readonly Stopwatch clock = new Stopwatch();
    private readonly List<Sample> samples = new List<Sample>();
    private readonly Dictionary<InputMode, int> observedModeFrames = new Dictionary<InputMode, int>();
    private Sample pending;
    private bool releasePending;
    private bool stopped;
    private double endMs;
    private double nextDeadline = IntervalMs;

    internal string Error { get; private set; }
    internal int AcknowledgedCount => samples.Count(sample => sample.AcknowledgedMs.HasValue);

    internal NativeAiUiAckProbe(Mouse mouse, Func<InputMode> inputMode, Func<string> openDialog)
    {
        this.mouse = mouse ?? throw new ArgumentNullException(nameof(mouse));
        this.inputMode = inputMode ?? throw new ArgumentNullException(nameof(inputMode));
        this.openDialog = openDialog ?? throw new ArgumentNullException(nameof(openDialog));
        if (EventSystem.current == null)
            throw new InvalidOperationException("Scripted input probe requires the actual scene EventSystem.");
        overlay = new GameObject("Scripted UI acknowledgment", typeof(RectTransform),
            typeof(Canvas), typeof(GraphicRaycaster));
        var canvas = overlay.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 32760;
        var button = new GameObject("Acknowledge", typeof(RectTransform), typeof(Image), typeof(Button));
        button.transform.SetParent(overlay.transform, false);
        target = button.GetComponent<RectTransform>();
        target.anchorMin = target.anchorMax = target.pivot = Vector2.zero;
        target.anchoredPosition = new Vector2(8, 8);
        target.sizeDelta = new Vector2(32, 32);
        button.GetComponent<Image>().color = new Color(.5f, .5f, .5f, .1f);
        button.GetComponent<Button>().onClick.AddListener(Acknowledge);
        Canvas.ForceUpdateCanvases();
    }

    // The real scene's own mode and dialog state; no stubbed acceptance predicate.
    internal static NativeAiUiAckProbe ForScene(Mouse mouse, UnityManager unity)
    {
        if (unity == null) throw new ArgumentNullException(nameof(unity));
        return new NativeAiUiAckProbe(mouse, () => unity.InputManager.InputMode, () => OpenDialog(unity));
    }

    internal static string OpenDialog(UnityManager unity)
    {
        if (unity.GameMenu != null && unity.GameMenu.IsOpen) return "GameMenu";
        if (unity.CampaignPresentation != null && unity.CampaignPresentation.IsOpen) return "CampaignPresentation";
        return null;
    }

    internal int ObservedFrames(InputMode mode) => observedModeFrames.TryGetValue(mode, out var count) ? count : 0;

    internal void Start() => clock.Start();

    internal void Frame()
    {
        if (stopped || !clock.IsRunning || Error != null) return;
        var mode = inputMode();
        observedModeFrames[mode] = ObservedFrames(mode) + 1;
        var violation = NativeUiAckAnalysis.NonmodalViolation(mode, openDialog());
        if (violation != null)
        {
            Error = "Unexpected modal state during noninteractive matched-work input probe: " + violation;
            return;
        }
        if (releasePending)
        {
            Queue(false);
            releasePending = false;
        }
        if (pending != null || clock.Elapsed.TotalMilliseconds < nextDeadline) return;
        if (samples.Count >= MaximumQueued)
        {
            Error = "Input probe exceeded its 300-second/600-sample bound.";
            return;
        }
        pending = new Sample { DueMs = nextDeadline, QueuedMs = clock.Elapsed.TotalMilliseconds, ModeAtQueue = mode };
        samples.Add(pending);
        nextDeadline += IntervalMs;
        Queue(true);
        releasePending = true;
    }

    private void Queue(bool pressed)
    {
        var point = RectTransformUtility.WorldToScreenPoint(null, target.TransformPoint(target.rect.center));
        var state = new MouseState { position = point };
        if (pressed) state = state.WithButton(MouseButton.Left);
        InputSystem.QueueStateEvent(mouse, state);
    }

    private void Acknowledge()
    {
        if (stopped || pending == null) return;
        pending.AcknowledgedMs = clock.Elapsed.TotalMilliseconds;
        pending = null;
    }

    internal void Stop()
    {
        if (stopped) return;
        endMs = clock.Elapsed.TotalMilliseconds;
        stopped = true;
        clock.Stop();
        if (releasePending || pending != null) Queue(false);
        releasePending = false;
    }

    internal JObject Report()
    {
        if (!stopped) throw new InvalidOperationException("Stop the input probe before reporting.");
        var queued = samples.Select(sample => new UiAckRequest(sample.DueMs, sample.QueuedMs, sample.AcknowledgedMs)).ToArray();
        var requests = NativeUiAckAnalysis.WithNeverQueued(queued, IntervalMs, endMs);
        var analysis = NativeUiAckAnalysis.Analyze(requests, endMs, Error);
        var rows = new JArray();
        for (var i = 0; i < requests.Count; i++)
        {
            var request = requests[i];
            rows.Add(new JObject
            {
                ["DueMs"] = request.DueMs,
                ["QueuedMs"] = request.QueuedMs,
                ["AcknowledgedMs"] = request.AcknowledgedMs,
                ["DeadlineToAckMs"] = request.AcknowledgedMs - request.DueMs,
                ["PendingLowerBoundMs"] = request.Pending ? endMs - request.DueMs : (double?)null,
                ["Status"] = !request.Pending ? "Acknowledged" : request.QueuedMs.HasValue ? "PendingQueued" : "NeverQueued",
                ["ModeAtQueue"] = i < samples.Count ? samples[i].ModeAtQueue.ToString() : null
            });
        }
        var modes = new JObject();
        foreach (var pair in observedModeFrames.OrderBy(pair => pair.Key.ToString(), StringComparer.Ordinal))
            modes[pair.Key.ToString()] = pair.Value;
        return new JObject
        {
            ["Schema"] = 2,
            ["Metric"] = "Scheduled scripted click deadline to real EventSystem Button.onClick; not physical input",
            ["AcceptedNonmodalInputModes"] = new JArray(InputMode.Game.ToString(), InputMode.AITurn.ToString()),
            ["CadenceMs"] = IntervalMs,
            ["AnalysisAtMs"] = endMs,
            ["TargetP95Ms"] = NativeUiAckAnalysis.TargetP95Ms,
            ["MinimumDue"] = NativeUiAckAnalysis.MinimumDue,
            ["Verdict"] = analysis.Verdict.ToString(),
            ["VerdictReason"] = analysis.Reason,
            ["Due"] = analysis.Due,
            ["Acknowledged"] = analysis.Acknowledged,
            ["PendingQueued"] = analysis.PendingQueued,
            ["NeverQueued"] = analysis.NeverQueued,
            ["CensoredDeadlineP95Ms"] = analysis.CensoredDeadlineP95Ms,
            ["MaxPendingLowerBoundMs"] = analysis.MaxPendingLowerBoundMs,
            ["CompletedOnlyDeadlineP95MsDiagnosticNotAcceptance"] = analysis.CompletedOnlyDeadlineP95Ms,
            ["CompletedOnlyQueueToAckP95MsDiagnosticNotAcceptance"] = analysis.CompletedOnlyQueueToAckP95Ms,
            ["ObservedModeFrames"] = modes,
            ["Error"] = Error,
            ["Requests"] = rows
        };
    }

    public void Dispose()
    {
        Stop();
        if (overlay != null) Object.DestroyImmediate(overlay);
    }

    private sealed class Sample
    {
        public double DueMs { get; set; }
        public double QueuedMs { get; set; }
        public double? AcknowledgedMs { get; set; }
        public InputMode ModeAtQueue { get; set; }
    }
}
