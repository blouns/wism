using System.Collections;
using Assets.Scripts.Managers;
using Assets.Scripts.Tests.PlayMode.Common;
using NUnit.Framework;
using UnityEngine;
using Wism.Client.Core;

/// <summary>
/// Bounded wait for a real committed-human-idle save permit attested by the native UnityManager
/// fixed-tick lifecycle. It never issues, attests or forges a permit; it only answers a pending
/// turn announcement so the native checkpoint can commit.
/// </summary>
public static class SavePermitTestWait
{
    public static IEnumerator Until(UnityManager unity, string context, float seconds = 30f)
    {
        Assert.That(unity, Is.Not.Null, context + ": no UnityManager.");
        Assert.That(unity.isActiveAndEnabled, Is.True, context + ": a disabled UnityManager never attests a save permit.");
        var deadline = Time.realtimeSinceStartup + seconds;
        while (!unity.HasCurrentSavePermit())
        {
            Assert.That(unity.IsExecutionHalted, Is.False, () => context + ": halted before a save permit: " + unity.FaultSummary);
            Assert.That(Time.realtimeSinceStartup, Is.LessThan(deadline),
                () => context + ": no committed-idle save permit within " + seconds + "s; " + Describe(unity));
            WismTestAction.AcknowledgeTurnAnnouncementIfPending(unity.InputManager);
            yield return null;
        }
    }

    public static string Describe(UnityManager unity)
    {
        var last = unity.GameManager?.ControllerProvider?.CommandController?.GetLastCommand();
        var player = Game.IsInitialized() ? Game.Current.GetCurrentPlayer() : null;
        return "execution=" + unity.ExecutionMode +
            " input=" + unity.InputManager?.InputMode +
            " state=" + (Game.IsInitialized() ? Game.Current.GameState.ToString() : "<none>") +
            " player=" + (player == null ? "<none>" : player.Clan.ShortName + (player.IsHuman ? "/human" : "/ai")) +
            " playerDead=" + player?.IsDead +
            " endTurnPending=" + unity.InputManager?.EndTurnPending +
            " lastCommandId=" + unity.LastCommandId + "/" + (last == null ? "<none>" : last.Id.ToString()) +
            " awaitingInitialLoad=" + unity.AwaitingInitialLoad +
            " awaitingTurnCheckpoint=" + unity.AwaitingTurnCheckpoint +
            " pendingRebuild=" + unity.HasPendingContextRebuild +
            " menuOpen=" + (unity.GameMenu != null && unity.GameMenu.IsOpen) +
            " campaignOpen=" + (unity.CampaignPresentation != null && unity.CampaignPresentation.IsOpen);
    }
}
