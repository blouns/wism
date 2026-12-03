using System;
using UnityEngine;

// Observer only. Never calls UnityManager.FixedUpdate or advances the game.
[DefaultExecutionOrder(-30000)]
public sealed class NativeAiFixedWorkBeforeClock : MonoBehaviour
{
    public Action Observe;
    public Exception Error;
    private void FixedUpdate()
    {
        if (Error != null) return;
        try { Observe?.Invoke(); }
        catch (Exception error) { Error = error; }
    }
}
