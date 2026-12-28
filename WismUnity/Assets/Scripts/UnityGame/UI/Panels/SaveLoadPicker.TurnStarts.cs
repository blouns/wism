using System;
using System.IO;
using Assets.Scripts.Managers;
using Assets.Scripts.Persistance.Entities;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using Wism.Client.Persistence;

namespace Assets.Scripts.UI
{
    public partial class SaveLoadPicker
    {
        private Button turnStartsButton;
        private Button latestTurn;
        private Button previousTurn;
        private Text turnStartMessage;
        private bool showingTurnStarts;
        private bool chosePrevious;
        private HumanTurnAutosave.Generation chosenTurn;
        private UnityManager owner;

        internal bool HasChosenTurnStart => !this.isSaving && this.chosenTurn != null;

        private void ResetTurnStarts()
        {
            this.chosenTurn = null;
            this.showingTurnStarts = false;
            if (this.turnStartsButton == null && !this.isSaving)
            {
                this.turnStartsButton = MakeButton("Autosaves", 142, 264, 45);
                SetLabel(this.turnStartsButton, "Autosaves (A)");
                this.turnStartsButton.onClick.AddListener(ShowTurnStarts);
                this.latestTurn = MakeButton("LatestTurn", 60, 690, 64);
                this.previousTurn = MakeButton("PreviousTurn", -14, 690, 64);
                this.turnStartMessage = new GameObject("RestoreNotice", typeof(RectTransform)).AddComponent<Text>();
                var message = this.turnStartMessage;
                message.gameObject.layer = this.gameObject.layer;
                message.rectTransform.SetParent(this.transform, false);
                message.rectTransform.sizeDelta = new Vector2(710, 110);
                message.rectTransform.anchoredPosition = new Vector2(0, -110);
                message.font = this.cancelButton.GetComponentInChildren<Text>(true).font;
                message.fontSize = 22;
                message.alignment = TextAnchor.MiddleCenter;
                message.color = Color.black;
                message.supportRichText = false;
                message.raycastTarget = false;
            }
            if (this.turnStartsButton == null) return;
            this.turnStartsButton.gameObject.SetActive(!this.isSaving);
            this.turnStartsButton.interactable = true;
            SetLabel(this.turnStartsButton, "Autosaves (A)");
            SetLabel(this.okButton, this.isSaving ? "Save" : "Load");
            this.okButton.interactable = false;
            this.SelectedIndex = -1;
            ToggleTurnRows(false);
        }

        private Button MakeButton(string name, float y, float width, float height)
        {
            var button = Instantiate(this.cancelButton, this.transform, false);
            button.name = name;
            button.onClick = new Button.ButtonClickedEvent();
            var rect = (RectTransform)button.transform;
            rect.anchoredPosition = new Vector2(0, y);
            rect.sizeDelta = new Vector2(width, height);
            var label = button.GetComponentInChildren<Text>(true);
            label.supportRichText = false;
            label.resizeTextForBestFit = true;
            label.resizeTextMinSize = 12;
            label.resizeTextMaxSize = 24;
            label.rectTransform.anchorMin = Vector2.zero;
            label.rectTransform.anchorMax = Vector2.one;
            label.rectTransform.offsetMin = new Vector2(6, 2);
            label.rectTransform.offsetMax = new Vector2(-6, -2);
            return button;
        }

        private static void SetLabel(Button button, string value) =>
            button.GetComponentInChildren<Text>(true).text = value;

        private void ToggleTurnRows(bool show)
        {
            for (int index = 0; index < 8; index++)
            {
                GetRowButton(index).gameObject.SetActive(!show);
                GetFilenameInputbox(index).gameObject.SetActive(!show);
            }
            this.latestTurn.gameObject.SetActive(show);
            this.previousTurn.gameObject.SetActive(show);
            this.turnStartMessage.gameObject.SetActive(show);
        }

        internal void ShowTurnStarts()
        {
            if (!this.isInitialized || this.isSaving || this.showingTurnStarts) return;
            this.showingTurnStarts = true;
            this.SelectedIndex = -1;
            this.okButton.interactable = false;
            SetLabel(this.okButton, "Load");
            SetLabel(this.turnStartsButton, "Autosaves");
            this.turnStartsButton.interactable = false;
            ToggleTurnRows(true);
            this.turnStartMessage.text = "Choose a turn start with 1 or 2.\nCancel returns to the eight manual slots.";
            var latest = BindTurn(this.latestTurn, false, null);
            BindTurn(this.previousTurn, true, latest);
            if (this.latestTurn.interactable) this.latestTurn.Select();
            else if (this.previousTurn.interactable) this.previousTurn.Select();
            else this.cancelButton.Select();
        }

        private HumanTurnAutosave.Generation BindTurn(Button row, bool previous, HumanTurnAutosave.Generation latest)
        {
            row.onClick.RemoveAllListeners();
            row.interactable = false;
            string title = previous ? "2. Previous" : "1. Latest";
            HumanTurnAutosave.Generation entry = null;
            try
            {
                entry = PersistanceManager.TurnStart(previous);
                var saved = PersistanceManager.ReadTurnStart(entry, this.owner);
                if (latest != null && latest.SessionId != entry.SessionId) title += " (earlier game)";
                string identity = $"{entry.HumanId}, turn {entry.Turn}  -  {saved.WorldName}";
                SetLabel(row, title + "  -  " + identity);
                row.interactable = true;
                row.onClick.AddListener(() =>
                {
                    this.chosenTurn = entry;
                    this.chosePrevious = previous;
                    this.okButton.interactable = true;
                    this.turnStartMessage.text = $"Pass to {entry.HumanId}. Load {title.Substring(3)}?\n" +
                        (this.owner.AwaitingInitialLoad ? "Manual saves will stay unchanged." : "Unsaved progress will be lost.") +
                        "\nPress Load or R to confirm. Cancel to go back.";
                });
            }
            catch (FileNotFoundException) { SetLabel(row, title + "  -  No turn saved yet"); }
            catch (DirectoryNotFoundException) { SetLabel(row, title + "  -  No turn saved yet"); }
            catch (Exception error) when (UnityManager.IsRecoverableAutosaveFailure(error))
            {
                SetLabel(row, title + "  -  Cannot read. Try another save.");
            }
            return entry;
        }

        internal UnityGameEntity ReadChosenTurnStart(UnityManager unity)
        {
            var fresh = PersistanceManager.TurnStart(this.chosePrevious);
            var chosen = this.chosenTurn;
            if (!HasChosenTurnStart || chosen.SessionId != fresh.SessionId || chosen.HumanId != fresh.HumanId ||
                chosen.Turn != fresh.Turn || chosen.SnapshotJson != fresh.SnapshotJson)
                throw new InvalidDataException("The autosave changed. Choose a turn again.");
            return PersistanceManager.ReadTurnStart(fresh, unity);
        }

        internal void HandleTurnStartKeys()
        {
            var keys = Keyboard.current;
            if (keys == null || !this.isInitialized || this.isSaving) return;
            if (keys.escapeKey.wasPressedThisFrame) Cancel();
            else if (!this.showingTurnStarts)
            {
                if (keys.aKey.wasPressedThisFrame) ShowTurnStarts();
            }
            else if (keys.digit1Key.wasPressedThisFrame && this.latestTurn.interactable) this.latestTurn.onClick.Invoke();
            else if (keys.digit2Key.wasPressedThisFrame && this.previousTurn.interactable) this.previousTurn.onClick.Invoke();
            else if (keys.rKey.wasPressedThisFrame && HasChosenTurnStart) Ok();
        }
    }
}
