using System.Collections;
using Assets.Scripts.Managers;
using Assets.Scripts.Telemetry;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Wism.Client.Core;
using Object = UnityEngine.Object;

public sealed partial class GameSetupPointerMatrixTests
{
    [UnityTest]
    public IEnumerator NativeUiProbe_ScheduledDeadlineIncludesStallBeforeInputWasQueued()
    {
        // Stall control only: the mode accessors are fixed here; fixture mode is proven separately below.
        using (var probe = new NativeAiUiAckProbe(mouse, () => InputMode.Game, () => null))
        {
            probe.Start();
            // Deliberate finite main-thread stall in the test, not production pacing.
            System.Threading.Thread.Sleep(700);
            for (var frame = 0; frame < 20 && probe.AcknowledgedCount == 0; frame++)
            {
                probe.Frame();
                yield return null;
            }
            probe.Stop();
            var report = probe.Report();
            Assert.That(probe.Error, Is.Null);
            Assert.That(probe.AcknowledgedCount, Is.GreaterThan(0),
                "Only the actual EventSystem button callback may acknowledge injected input.");
            var first = report["Requests"][0];
            Assert.That((string)first["Status"], Is.EqualTo("Acknowledged"));
            Assert.That((double)first["QueuedMs"] - (double)first["DueMs"], Is.GreaterThanOrEqualTo(190),
                "A late test coroutine must not erase the wall-time delay before injection.");
            Assert.That((double)first["DeadlineToAckMs"], Is.GreaterThanOrEqualTo(190));
            Assert.That((string)report["Verdict"], Is.Not.EqualTo("Pass"), "One stalled sample cannot pass the target.");
        }
    }

    // Real all-AI native fixture settings and scene; the probe reads the scene's own InputManager
    // and dialogs. AITurn must be accepted, and real modal modes set via base APIs must be rejected.
    [UnityTest, Timeout(120000), Category("NativeUiProbeControls")]
    public IEnumerator NativeUiProbe_AllAiFixtureAcceptsAiTurnAndRejectsModalModes()
    {
        yield return SetViewport(1280, 720);
        var settings = AutonomousPlaytest.Settings();
        settings.ObserveAiMovement = false;
        settings.ShowAiCombat = false;
        UnityManager.SetNewGameSettings(settings);
        SceneManager.LoadScene("Illuria");
        UnityManager unity = null;
        yield return WaitFor(() => SceneManager.GetActiveScene().name == "Illuria" &&
            (unity = Object.FindAnyObjectByType<UnityManager>()) != null &&
            unity.ExecutionMode == ExecutionMode.Running && Game.IsInitialized() && unity.InputManager != null &&
            !Game.Current.GetCurrentPlayer().IsHuman && unity.InputManager.InputMode == InputMode.AITurn,
            "All-AI native fixture reaches its AI turn input mode");
        var input = unity.InputManager;
        Assert.That(input.InputMode, Is.EqualTo(InputMode.AITurn), "Observed all-AI fixture mode");
        Assert.That(NativeAiUiAckProbe.OpenDialog(unity), Is.Null);
        Assert.That(NativeUiAckAnalysis.NonmodalViolation(input.InputMode, NativeAiUiAckProbe.OpenDialog(unity)), Is.Null,
            "The probe's acceptance predicate must accept the fixture's AITurn mode.");

        using (var probe = NativeAiUiAckProbe.ForScene(mouse, unity))
        {
            probe.Start();
            var deadline = Time.realtimeSinceStartup + 10;
            while (probe.AcknowledgedCount == 0 && probe.Error == null && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
                probe.Frame();
            }
            Assert.That(probe.Error, Is.Null, "AITurn is nonmodal for the probe");
            Assert.That(probe.ObservedFrames(InputMode.AITurn), Is.GreaterThan(0));
            Assert.That(probe.AcknowledgedCount, Is.GreaterThan(0), "Real EventSystem acknowledgment during AITurn");

            // Same frame, no yield: the AI driver cannot restore AITurn before the probe samples it.
            var prior = input.InputMode;
            input.SetInputMode(InputMode.WaitForKey);
            try { probe.Frame(); }
            finally { input.SetInputMode(prior); }
            Assert.That(probe.Error, Does.Contain("InputMode.WaitForKey"));
        }

        using (var probe = NativeAiUiAckProbe.ForScene(mouse, unity))
        {
            probe.Start();
            var prior = input.InputMode;
            input.SetInputMode(InputMode.UI);
            try { probe.Frame(); }
            finally { input.SetInputMode(prior); }
            Assert.That(probe.Error, Does.Contain("InputMode.UI"));
        }
    }
}
