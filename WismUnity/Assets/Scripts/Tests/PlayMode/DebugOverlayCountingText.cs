using UnityEngine.UI;

public sealed class DebugOverlayCountingText : Text
{
    public int AssignmentCount { get; private set; }

    public override string text
    {
        get => base.text;
        set
        {
            AssignmentCount++;
            base.text = value;
        }
    }
}
