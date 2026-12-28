using Assets.Scripts.Managers;
using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Assets.Scripts.UI
{
    public partial class SaveLoadPicker : MonoBehaviour
    {
        public readonly string DefaultFilenameFormat = "WISM{0}.SAV";
        public const int MaxSaveNameLength = 32;
        private const int MinNameFontSize = 8;

        [SerializeField]
        private Button okButton;
        [SerializeField]
        private Button cancelButton;

        private bool isInitialized;
        private string[] filenames;
        private bool isSaving;
        private Text nameNeeded;
        private readonly int[] baseNameFontSizes = new int[8];
        private readonly UnityEngine.Events.UnityAction<string>[] nameEditedHandlers = new UnityEngine.Events.UnityAction<string>[8];

        public int SelectedIndex { get; private set; }
        public OkCancel OkCancelResult { get; private set; }

        public void Initialize(UnityManager unityGame, bool isSaving)
        {
            if (unityGame is null)
            {
                throw new ArgumentNullException(nameof(unityGame));
            }

            this.isInitialized = false;
            this.gameObject.SetActive(true);
            this.okButton.interactable = false;
            this.cancelButton.interactable = true;
            this.SelectedIndex = -1;
            this.OkCancelResult = OkCancel.Picking;
            this.isSaving = isSaving;
            this.owner = unityGame;
            ResetTurnStarts();
            ShowNameNeeded(false);

            if (this.isSaving)
            {
                this.okButton.GetComponentInChildren<Text>().text = "Save";
            }
            else
            {
                this.okButton.GetComponentInChildren<Text>().text = "Load";
            }

            this.filenames = GetSavedFileNames();
            Canvas.ForceUpdateCanvases();
            RenderRows();

            this.isInitialized = true;
        }

        public bool IsInitialized()
        {
            return this.isInitialized;
        }

        public void SetCurrentItem(int index)
        {
            if (index < 0 || this.filenames == null || index >= this.filenames.Length ||
                (!this.isSaving && !File.Exists(this.filenames[index])))
            {
                this.SelectedIndex = -1;
                this.okButton.interactable = false;
                this.okButton.GetComponentInChildren<Text>().text = this.isSaving ? "Save" : "Load";
                ShowNameNeeded(false);
                return;
            }

            this.SelectedIndex = index;
            this.okButton.GetComponentInChildren<Text>().text = (this.isSaving ? "Save " : "Load ") + (index + 1);
            bool missing = IsNameMissing();
            this.okButton.interactable = !missing;
            ShowNameNeeded(missing);
        }

        private bool IsNameMissing() => this.isSaving && string.IsNullOrWhiteSpace(GetCurrentSaveName());

        private void ShowNameNeeded(bool show)
        {
            if (this.nameNeeded == null)
            {
                if (!show) return;
                // Use the gap between the two existing buttons without intercepting clicks.
                var ok = (RectTransform)this.okButton.transform;
                var cancel = (RectTransform)this.cancelButton.transform;
                var style = this.okButton.GetComponentInChildren<Text>(true);
                var label = new GameObject("SaveNameNeeded", typeof(RectTransform)).AddComponent<Text>();
                label.gameObject.layer = this.gameObject.layer;
                var rect = label.rectTransform;
                rect.SetParent(this.transform, false);
                rect.anchorMin = ok.anchorMin;
                rect.anchorMax = ok.anchorMax;
                float left = ok.anchoredPosition.x + ok.rect.xMax;
                float right = cancel.anchoredPosition.x + cancel.rect.xMin;
                rect.anchoredPosition = new Vector2((left + right) / 2f, ok.anchoredPosition.y + ok.rect.center.y);
                rect.sizeDelta = new Vector2(right - left - 16f, ok.rect.height);
                label.font = style.font;
                label.fontSize = 24;
                label.color = style.color;
                label.alignment = TextAnchor.MiddleCenter;
                label.raycastTarget = false;
                this.nameNeeded = label;
            }
            this.nameNeeded.gameObject.SetActive(show);
            if (show) this.nameNeeded.text = "Type a name for slot " + (this.SelectedIndex + 1) + ".";
        }

        public string GetCurrentFilename()
        {
            if (this.SelectedIndex < 0)
            {
                return null;
            }

            return this.filenames[this.SelectedIndex];
        }

        public string GetCurrentSaveName()
        {
            if (this.SelectedIndex < 0)
            {
                return null;
            }

            return this.transform.Find("Filename" + (this.SelectedIndex + 1))
                    .transform
                    .GetComponentInChildren<InputField>()
                    .text;
        }

        public void Ok()
        {
            if (this.showingTurnStarts)
            {
                if (this.chosenTurn == null) return;
                this.OkCancelResult = OkCancel.Ok;
                Close();
                return;
            }
            if (this.SelectedIndex < 0)
            {
                // Nothing to select
                Cancel();
                return;
            }

            if (IsNameMissing())
            {
                SetCurrentItem(this.SelectedIndex);
                return;
            }

            this.OkCancelResult = OkCancel.Ok;
            Close();
        }

        public void Cancel()
        {
            if (this.showingTurnStarts)
            {
                ResetTurnStarts();
                this.turnStartsButton.Select();
                return;
            }
            this.SelectedIndex = -1;
            this.OkCancelResult = OkCancel.Cancel;
            Close();
        }

        public void OnFieldSelect(int index)
        {
            SetCurrentItem(index);
            var filenameInput = GetFilenameInputbox(index);

            if (this.isSaving)
            {
                // Select the input field for this row
                EventSystem.current.SetSelectedGameObject(filenameInput.gameObject);
            }
        }

        private Transform GetFilenameInputbox(int index)
        {
            return this.transform.Find("Filename" + (index + 1));
        }

        private void Close()
        {
            this.isInitialized = false;
            this.gameObject.SetActive(false);
        }

        private void RenderRows()
        {
            for (int i = 0; i < 8; i++)
            {
                var rowButton = GetRowButton(i);
                var filenameInput = GetFilenameInputbox(i);
                var inputField = filenameInput.GetComponent<InputField>();

                SaveSlotFocus.Bind(this, inputField, i);
                inputField.enabled = this.isSaving;
                // Reading an existing name must not truncate it, even when opening the Save picker.
                inputField.characterLimit = 0;
                rowButton.interactable = this.isSaving;

                if (File.Exists(this.filenames[i]))
                {
                    // Existing file for this slot
                    SetSaveName(i, inputField);

                    // Allow load only on existing saves
                    rowButton.interactable = true;
                }
                else
                {
                    // Clear slot as there is no existing file save
                    inputField.text = this.isSaving ? "WISM " + (i + 1) : string.Empty;
                    rowButton.interactable = this.isSaving;
                }

                inputField.characterLimit = this.isSaving ? Math.Max(MaxSaveNameLength, inputField.text.Length) : 0;
                FitNameText(i, inputField);
                if (this.nameEditedHandlers[i] == null)
                {
                    int row = i;
                    this.nameEditedHandlers[i] = _ => FitNameText(row, inputField);
                    inputField.onValueChanged.AddListener(this.nameEditedHandlers[i]);
                }
            }
        }

        private void FitNameText(int index, InputField inputField)
        {
            var text = inputField.textComponent;
            if (text == null) return;
            if (this.baseNameFontSizes[index] == 0) this.baseNameFontSizes[index] = text.fontSize;
            text.fontSize = this.baseNameFontSizes[index];
            float width = ((RectTransform)text.transform).rect.width;
            // A single-line InputField forces overflow and displays only a window of its value;
            // measure the complete value instead of that window or Text's best-fit result.
            while (width > 0 && text.fontSize > MinNameFontSize && MeasureNameWidth(text, inputField.text) > width)
                text.fontSize--;
            inputField.ForceLabelUpdate();
        }

        private static float MeasureNameWidth(Text text, string value)
        {
            return text.cachedTextGeneratorForLayout.GetPreferredWidth(value ?? string.Empty,
                text.GetGenerationSettings(Vector2.zero)) / text.pixelsPerUnit;
        }

        private void OnDestroy()
        {
            for (int i = 0; i < this.nameEditedHandlers.Length; i++)
            {
                if (this.nameEditedHandlers[i] == null) continue;
                var row = GetFilenameInputbox(i);
                var input = row == null ? null : row.GetComponent<InputField>();
                if (input != null) input.onValueChanged.RemoveListener(this.nameEditedHandlers[i]);
            }
        }

        private Button GetRowButton(int index)
        {
            var button = this.transform.Find("Button" + (index + 1));
            if (button == null)
            {
                throw new ArgumentOutOfRangeException(nameof(index), index, "Row not found.");
            }

            return button.GetComponent<Button>();
        }

        private void SetSaveName(int i, InputField inputField)
        {
            string saveName = "WISM + " + (i + 1);

            try
            {
                saveName = GetSaveNameFromFile(this.filenames[i]);
            }
            catch (Exception ex)
            {
                // Swallow and use default as there might be some change to format
                // handled elsewhere. 
                Debug.LogError(ex.Message);
            }

            inputField.text = saveName;
        }

        private string GetSaveNameFromFile(string path)
        {
            if (!File.Exists(path))
            {
                throw new FileNotFoundException(path);
            }

            // Stream only the top-level display name, preserving JSON escapes
            // without deserializing the complete world for every slot.
            using (var stream = File.OpenText(path))
            using (var reader = new JsonTextReader(stream))
            {
                while (reader.Read())
                {
                    if (reader.TokenType == JsonToken.PropertyName && reader.Depth == 1 &&
                        string.Equals(reader.Value as string, "DisplayName", StringComparison.Ordinal) &&
                        reader.Read() && reader.TokenType == JsonToken.String)
                        return (string)reader.Value;
                }
            }

            throw new FileLoadException("File could not be loaded", path);
        }

        private string[] GetSavedFileNames()
        {
            return Enumerable.Range(1, 8)
                .Select(slot => Path.Combine(PersistanceManager.SaveDirectory, String.Format(this.DefaultFilenameFormat, slot)))
                .ToArray();
        }

        public void Clear()
        {
            this.chosenTurn = null;
            if (this.latestTurn != null)
            {
                this.latestTurn.onClick.RemoveAllListeners();
                this.previousTurn.onClick.RemoveAllListeners();
            }
            this.SelectedIndex = -1;
            this.OkCancelResult = OkCancel.None;
        }
    }
}
