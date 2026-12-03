using UnityEngine;

// Scheduler observations only; this does not instrument either manager.
public sealed class RenderWitnessFixedCounter : MonoBehaviour
{
    public int Steps { get; private set; }

    private void FixedUpdate() { Steps++; }
}
