using System;
using UnityEngine;

// Test-only observer, after UnityManager's default-order FixedUpdate. Never drives AI.
[DefaultExecutionOrder(30000)]
public sealed class NativeAiResponsivenessClock : MonoBehaviour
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
