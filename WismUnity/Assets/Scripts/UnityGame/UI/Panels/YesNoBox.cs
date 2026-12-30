using Assets.Scripts.Managers;
using Assets.Scripts.UI;
using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

public class YesNoBox : MonoBehaviour
{
    private Text notificationText;
    private CanvasGroup canvasGroup;
    private bool? answer;
    private UnityManager unityManager;
    private int dockFontSize;
    private Vector2 lastDockParentSize;
    private int askedFrame = -1;
    private bool awaitingPointerRelease;
    private int releasedFrame = -1;
    private int reportId;
    private int reportTurn;
    private int rejectedReports;
    private static int nextReportId;

    public bool? Answer { get => this.answer; set => this.answer = value; }

    public bool Cancelled { get; private set; }

    public void Start()
    {
        var yesNoGO = this.gameObject;

        this.unityManager = GameObject.FindGameObjectWithTag("UnityManager")
            .GetComponent<UnityManager>();
        this.notificationText = yesNoGO.transform.Find("Message").GetComponent<Text>();
        this.canvasGroup = yesNoGO.GetComponent<CanvasGroup>();
    }

    public void Update()
    {
        // A press that began on a previous prompt must be fully released before this
        // prompt's buttons accept it. The release frame itself still counts as held.
        if (this.awaitingPointerRelease) RefreshReleaseGuard();

        // Keys pressed on the frame a prompt opens belong to the previous prompt.
        if (this.canvasGroup != null && IsActive() && Time.frameCount > this.askedFrame)
        {
            if (WismUiInputAdapter.CancelPressedThisFrame()) No();
            else if (IsAcknowledgeOnly() && !OwnControlSelected() && WismUiInputAdapter.ItemPickerConfirmPressed()) Yes();
        }
        if (this.Answer.HasValue || this.Cancelled)
        {
            Hide();
        }
    }

    public void Ask(string message, params object[] args)
    {
        if (message is null)
        {
            throw new ArgumentNullException(nameof(message));
        }

        var text = String.Format(message, args);
        // Processors re-ask every frame while waiting; only a newly opened prompt resets input.
        var newPrompt = this.canvasGroup == null || !IsActive() || this.notificationText.text != text;
        this.notificationText.text = text;
        Clear();
        if (newPrompt) ResetInteractionState();
        Show();
    }

    /// <summary>
    /// True while a pointer press that started before this prompt opened is still held.
    /// Button answers are ignored until it is released.
    /// </summary>
    public bool AwaitingPointerRelease => this.awaitingPointerRelease;

    // Each prompt reuses the same buttons. Drop any selection, hover, or press state the
    // previous prompt left behind so the new prompt starts neutral and needs its own input.
    private void ResetInteractionState()
    {
        this.askedFrame = Time.frameCount;
        this.releasedFrame = -1;
        this.awaitingPointerRelease = PrimaryPointerHeldOrReleasedThisFrame();
        if (this.awaitingPointerRelease) RefreshReleaseGuard();

        var events = EventSystem.current;
        var selected = events != null ? events.currentSelectedGameObject : null;
        if (selected != null && selected.transform.IsChildOf(this.transform))
        {
            events.SetSelectedGameObject(null);
        }

        foreach (var selectable in GetComponentsInChildren<Selectable>(true))
        {
            if (!selectable.enabled) continue;
            // Selectable.OnDisable clears pointer-inside, pointer-down and selection state
            // and snaps the visual transition back to Normal.
            selectable.enabled = false;
            selectable.enabled = true;
        }
    }

    // When one of this prompt's controls is selected (for example End Report reached with
    // the keyboard), Enter belongs to the EventSystem submit for that control, not to OK.
    private bool OwnControlSelected()
    {
        var selected = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
        return selected != null && selected.transform.IsChildOf(this.transform);
    }

    private bool IsAcknowledgeOnly()
    {
        var ok = this.transform.Find("OkButton");
        var yes = this.transform.Find("YesButton");
        return ok != null && ok.gameObject.activeSelf && (yes == null || !yes.gameObject.activeSelf);
    }

    private void RefreshReleaseGuard()
    {
        // A second press can begin on the very next frame. Do not require an
        // intervening idle Update, but reject the original release in either
        // EventSystem/Update order.
        if (this.releasedFrame >= 0 && this.releasedFrame != Time.frameCount)
            this.awaitingPointerRelease = false;
        else if (!PrimaryPointerHeldOrReleasedThisFrame())
            this.awaitingPointerRelease = false;
        else if (this.reportId != 0 && !PrimaryPointerHeldOrReleasedThisFrame(false))
            this.releasedFrame = Time.frameCount;
    }

    private static bool PrimaryPointerHeldOrReleasedThisFrame(bool includeRelease = true)
    {
        if (Input.GetMouseButton(0) || (includeRelease && Input.GetMouseButtonUp(0))) return true;
#if ENABLE_INPUT_SYSTEM
        var mouse = Mouse.current;
        if (mouse != null && (mouse.leftButton.isPressed || (includeRelease && mouse.leftButton.wasReleasedThisFrame))) return true;
        var touch = Touchscreen.current;
        if (touch != null && (touch.primaryTouch.press.isPressed || (includeRelease && touch.primaryTouch.press.wasReleasedThisFrame))) return true;
#endif
        return false;
    }

    public bool IsActive()
    {
        return this.canvasGroup.alpha == 1f;
    }

    public void AskFullWidth(string message)
    {
        var rect = (RectTransform)this.transform;
        var parent = (RectTransform)rect.parent;
        if (!IsActive() || this.lastDockParentSize != parent.rect.size)
        {
            LayoutDock(rect, parent);
        }
        Ask(message);
    }

    public void AskReport(string message, int turn)
    {
        if (!IsActive() || this.notificationText.text != message)
        {
            this.reportId = ++nextReportId;
            this.reportTurn = turn;
            this.rejectedReports = 0;
            TraceReport("open");
        }
        AskFullWidth(message);
    }

    public void ConsumeReport(string action, int remaining)
    {
        TraceReport($"consumed={action} remaining={remaining} closed=true");
        this.reportId = 0;
    }

    private void TraceReport(string detail)
    {
        Debug.Log($"[Report] turn={this.reportTurn} panel={name} prompt={this.reportId} frame={Time.frameCount} {detail}");
    }

    private bool AcceptAction(string action)
    {
        if (this.reportId == 0) return !this.awaitingPointerRelease;
        if (this.awaitingPointerRelease) RefreshReleaseGuard();
        var reason = this.awaitingPointerRelease ? "previous-press" :
            this.Cancelled || this.Answer.HasValue ? "already-answered" : null;
        if (reason == null || this.rejectedReports++ < 2)
        {
            var source = PrimaryPointerHeldOrReleasedThisFrame() ? "pointer-active" :
                WismUiInputAdapter.ItemPickerConfirmPressed() ? "confirm-active" :
                WismUiInputAdapter.CancelPressedThisFrame() ? "cancel-active" : "callback";
            TraceReport($"action={action} input={source} result={reason ?? "accepted"}");
        }
        return reason == null;
    }

    private void LayoutDock(RectTransform rect, RectTransform parent)
    {
        var dock = UnityUtilities.GameObjectHardFind("InformationPanel")?.transform as RectTransform;
        this.lastDockParentSize = parent.rect.size;
        var canvas = GetComponentInParent<Canvas>();
        var scale = canvas != null ? Mathf.Max(0.01f, canvas.scaleFactor) : 1f;
        // Convert the status panel's world-space text into this canvas's local units.
        float hudHeight = 0f;
        float em = 18f / scale;
        if (dock != null)
        {
            var corners = new Vector3[4];
            dock.GetWorldCorners(corners);
            hudHeight = parent.InverseTransformPoint(corners[1]).y - parent.rect.yMin;
            var sample = dock.GetComponentInChildren<Text>(true);
            if (sample != null)
                em = parent.InverseTransformVector(sample.transform.TransformVector(Vector3.up * sample.fontSize)).magnitude;
        }
        dockFontSize = Mathf.RoundToInt(Mathf.Clamp(em, 16f / scale, 28f / scale));
        float padding = Mathf.Max(10f / scale, dockFontSize * .55f);
        float buttonHeight = Mathf.Max(36f / scale, dockFontSize * 1.8f);
        float lineHeight = dockFontSize * 1.4f;
        float height = Mathf.Max(hudHeight, padding * 3f + buttonHeight + 2f * lineHeight);

        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.right;
        rect.pivot = new Vector2(0.5f, 0f);
        rect.sizeDelta = new Vector2(0f, Mathf.Min(height, parent.rect.height));
        rect.anchoredPosition = Vector2.zero;
        rect.localScale = Vector3.one;
        rect.SetAsLastSibling();

        // Message-only docks (deliveries) center the message in the whole band above the
        // buttons instead of pinning it to the top edge over an empty question row.
        var question = this.transform.Find("Question");
        var textBottom = (2f * padding + buttonHeight) / height;
        var textTop = 1f - padding / height;
        if (question != null && question.gameObject.activeSelf)
        {
            var split = (textBottom + textTop) * 0.5f;
            PlaceDockControl("Message", new Vector2(0.04f, split), new Vector2(0.96f, textTop));
            PlaceDockControl("Question", new Vector2(0.04f, textBottom), new Vector2(0.96f, split));
        }
        else
        {
            PlaceDockControl("Message", new Vector2(0.04f, textBottom), new Vector2(0.96f, textTop));
        }
        if (this.transform.Find("Message") is RectTransform message &&
            message.GetComponent<Text>() is Text messageText)
        {
            messageText.alignment = TextAnchor.MiddleCenter;
            messageText.horizontalOverflow = HorizontalWrapMode.Wrap;
            messageText.verticalOverflow = VerticalWrapMode.Truncate;
        }
        var buttons = new System.Collections.Generic.List<RectTransform>();
        foreach (var name in new[] { "YesButton", "NoButton", "OkButton", "CancelButton", "AcceptAllButton" })
            if (this.transform.Find(name) is RectTransform button && button.gameObject.activeSelf)
                buttons.Add(button);
        if (buttons.Count > 0)
        {
            var gap = Mathf.Max(12f / scale, padding);
            var width = Mathf.Min(240f / scale, dockFontSize * 9f, (rect.rect.width * 0.92f - gap * (buttons.Count - 1)) / buttons.Count);
            var left = -(width * buttons.Count + gap * (buttons.Count - 1)) * 0.5f;
            for (var i = 0; i < buttons.Count; i++)
            {
                var button = buttons[i];
                PlaceDockControl(button.name, new Vector2(0.5f, padding / height), new Vector2(0.5f, (padding + buttonHeight) / height));
                button.offsetMin = new Vector2(left + i * (width + gap), 0f);
                button.offsetMax = new Vector2(left + i * (width + gap) + width, 0f);
            }
        }
    }

    private void PlaceDockControl(string name, Vector2 min, Vector2 max)
    {
        if (!(this.transform.Find(name) is RectTransform control)) return;
        control.anchorMin = min;
        control.anchorMax = max;
        control.offsetMin = control.offsetMax = Vector2.zero;
        var label = control.GetComponentInChildren<Text>(true);
        if (label != null)
        {
            label.fontSize = dockFontSize;
            label.resizeTextMaxSize = label.fontSize;
            label.resizeTextMinSize = Mathf.Min(10, label.fontSize);
            label.resizeTextForBestFit = true;
        }
    }

    private void Show()
    {
        this.canvasGroup.alpha = 1f;
        this.canvasGroup.interactable = true;
        this.canvasGroup.blocksRaycasts = true;

        // Automatic "Yes" if non-interactive UI
        if (!this.unityManager.InteractiveUI)
        {
            this.Answer = true;
        }
    }

    private void Hide()
    {
        this.canvasGroup.alpha = 0f;
        this.canvasGroup.interactable = false;
        this.canvasGroup.blocksRaycasts = false;
    }

    public void Clear()
    {
        this.Answer = null;
        this.Cancelled = false;
        // A processor may consume the answer before Update sees it.
        if (this.canvasGroup != null) Hide();
    }

    public void Yes()
    {
        if (!AcceptAction("yes")) return;
        this.Answer = true;
    }

    public void No()
    {
        if (!AcceptAction("no")) return;
        this.Answer = false;
    }

    public void Cancel()
    {
        if (!AcceptAction("cancel")) return;
        this.Cancelled = true;
    }
}
