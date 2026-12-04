using System;
using Assets.Scripts.Managers;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Assets.Scripts.UI
{
    /// <summary>
    /// Shown only after execution halts. Offers loads that rebuild a fresh context and Exit.
    /// It never reads or replays the failed command queue and never saves the faulted state.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class RecoveryPanel : MonoBehaviour
    {
        private UnityManager manager;
        private GameObject canvasRoot;
        private Text summary;
        private Text status;

        public bool IsShown => canvasRoot != null && canvasRoot.activeSelf;
        public string StatusText => status != null ? status.text : string.Empty;
        public string SummaryText => summary != null ? summary.text : string.Empty;

        public void Initialize(UnityManager owner) => manager = owner ?? throw new ArgumentNullException(nameof(owner));

        public void Show()
        {
            if (manager == null || !manager.IsExecutionHalted) return;
            EnsureCanvas();
            summary.text = "WISM stopped this game to protect your saves.\n" +
                "Diagnostic " + manager.FaultDiagnosticId + ": " + manager.FaultSummary +
                "\nLoad a save or autosave to continue, or exit. The stopped game cannot be saved.";
            status.text = string.Empty;
            canvasRoot.SetActive(true);
            if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
        }

        public void SetStatus(string message)
        {
            EnsureCanvas();
            status.text = message ?? string.Empty;
        }

        private void EnsureCanvas()
        {
            if (canvasRoot != null) return;
            canvasRoot = new GameObject("RecoveryCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasRoot.transform.SetParent(transform, false);
            var canvas = canvasRoot.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            // Above every gameplay, menu, and campaign surface.
            canvas.sortingOrder = 2000;
            var scaler = canvasRoot.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1024, 768);
            scaler.matchWidthOrHeight = 1;

            // Full-screen raycast blocker: no click reaches the halted world.
            var backdrop = new GameObject("RecoveryBackdrop", typeof(RectTransform), typeof(Image));
            backdrop.transform.SetParent(canvasRoot.transform, false);
            var backdropImage = backdrop.GetComponent<Image>();
            backdropImage.color = new Color(0, 0, 0, 0.6f);
            backdropImage.raycastTarget = true;
            var rect = (RectTransform)backdrop.transform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;

            var panel = WismUiFactory.CreateVerticalPanel(backdrop.transform, "RecoveryPanel");
            panel.anchorMin = panel.anchorMax = panel.pivot = new Vector2(0.5f, 0.5f);
            panel.sizeDelta = new Vector2(720, 440);
            WismUiFactory.CreateText(panel, "RecoveryHeading", "Game stopped", 28, TextAnchor.MiddleCenter);
            summary = WismUiFactory.CreateText(panel, "RecoverySummary", string.Empty, 16, TextAnchor.UpperLeft);
            summary.horizontalOverflow = HorizontalWrapMode.Wrap;

            var autosaves = WismUiFactory.CreateRow(panel, "RecoveryAutosaveRow");
            Bind(WismUiFactory.CreateButton(autosaves, "RecoveryLatestAutosave", "Latest Autosave",
                "recovery.autosave.latest", "recovery.autosave.latest", overlapPriority: 100), () => manager.RecoverFromAutosave(false), minimumWidth: 200f);
            Bind(WismUiFactory.CreateButton(autosaves, "RecoveryPreviousAutosave", "Previous Checkpoint",
                "recovery.autosave.previous", "recovery.autosave.previous", overlapPriority: 100), () => manager.RecoverFromAutosave(true), minimumWidth: 200f);

            var slots = WismUiFactory.CreateRow(panel, "RecoverySlotRow");
            for (int slot = 1; slot <= UnityManager.SaveLoadPickerSlotCount; slot++)
            {
                int captured = slot;
                Bind(WismUiFactory.CreateButton(slots, "RecoverySlot" + slot, "Slot " + slot,
                    "recovery.slot." + slot, "recovery.slot." + slot, overlapPriority: 100), () => manager.RecoverFromSaveSlot(captured));
            }

            status = WismUiFactory.CreateText(panel, "RecoveryStatus", string.Empty, 16, TextAnchor.MiddleLeft);
            status.horizontalOverflow = HorizontalWrapMode.Wrap;
            Bind(WismUiFactory.CreateButton(panel, "RecoveryExit", "Exit",
                "recovery.exit", "recovery.exit", overlapPriority: 100), () => manager.ExitFromRecovery());
            WismUiSurface.Ensure(canvasRoot, "recovery", WismUiControlState.Normal);
            canvasRoot.SetActive(false);
        }

        private static void Bind(Button button, Action action, float minimumWidth = 72f)
        {
            var layout = button.GetComponent<LayoutElement>();
            layout.minWidth = minimumWidth;
            layout.minHeight = 32f;
            layout.preferredHeight = 32f;
            button.onClick.AddListener(() => action());
        }
    }
}
