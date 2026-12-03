using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Assets.Scripts.UI
{
    /// <summary>Where the overview's picture came from.</summary>
    public enum ArmyPortraitSource
    {
        /// <summary>A dedicated large portrait from Resources/UI/ArmyPortraits.</summary>
        Portrait,
        /// <summary>No portrait exists; the clan's map sprite is shown enlarged.</summary>
        MapSpriteFallback,
        /// <summary>No artwork at all; a text placeholder is shown.</summary>
        None
    }

    /// <summary>Values shown by the production army overview, read from live definitions.</summary>
    public sealed class ProductionArmyOverviewModel
    {
        public ProductionArmyOverviewModel(string armyInfoName, string armyDisplayName, string cityName, int moves, int strength)
        {
            ArmyInfoName = armyInfoName;
            ArmyDisplayName = armyDisplayName;
            CityName = cityName;
            Moves = moves;
            Strength = strength;
        }

        public string ArmyInfoName { get; }
        public string ArmyDisplayName { get; }
        public string CityName { get; }
        public int Moves { get; }
        public int Strength { get; }
    }

    /// <summary>
    /// Detects a double-click on a production option. The button's own single-click action
    /// is untouched; this only reports the second click of a quick pair. The last click is
    /// tracked centrally across all options, so A-B-A is never a double-click on A.
    /// </summary>
    public sealed class ProductionOptionDoubleClick : MonoBehaviour, IPointerClickHandler
    {
        public const float WindowSeconds = 0.35f;
        const float MaxTravelPixels = 32f;

        static ProductionOptionDoubleClick lastTarget;
        static float lastClickTime = float.NegativeInfinity;
        static Vector2 lastClickPosition;

        public Action DoubleClicked { get; set; }

        public void OnPointerClick(PointerEventData eventData)
        {
            if (eventData == null || eventData.button != PointerEventData.InputButton.Left) return;
            var selectable = GetComponent<Selectable>();
            if (selectable != null && (!selectable.IsActive() || !selectable.IsInteractable()))
            {
                ResetClick();
                return;
            }

            var now = Time.realtimeSinceStartup;
            if (lastTarget == this &&
                now - lastClickTime <= WindowSeconds &&
                (eventData.position - lastClickPosition).sqrMagnitude <= MaxTravelPixels * MaxTravelPixels)
            {
                // A third quick click starts a new pair rather than reopening.
                ResetAll();
                DoubleClicked?.Invoke();
                return;
            }

            // Any click on another option replaces the pending first click.
            lastTarget = this;
            lastClickTime = now;
            lastClickPosition = eventData.position;
        }

        /// <summary>Forgets a pending first click if it was on this option.</summary>
        public void ResetClick()
        {
            if (lastTarget == this) ResetAll();
        }

        /// <summary>Forgets any pending first click on any option.</summary>
        public static void ResetAll()
        {
            lastTarget = null;
            lastClickTime = float.NegativeInfinity;
        }

        void OnDisable() => ResetClick();
    }

    /// <summary>
    /// Modal army overview opened from a production option: portrait, type, producing city,
    /// Move and Strength, dismissed with OK, Enter or Escape. Opening and closing never change
    /// production state. A full-screen shield blocks clicks to everything underneath.
    /// </summary>
    public sealed class ProductionArmyOverview : MonoBehaviour
    {
        public const string PortraitResourceFolder = "UI/ArmyPortraits/";
        const float PreferredWidth = 520f;
        const float PreferredHeight = 560f;

        RectTransform pane;
        int openedFrame = -1;

        public Text TitleText { get; private set; }
        public Text CityText { get; private set; }
        public Text MovesText { get; private set; }
        public Text StrengthText { get; private set; }
        public Text PortraitNote { get; private set; }
        public Image Portrait { get; private set; }
        public Button OkButton { get; private set; }
        public ArmyPortraitSource PortraitSource { get; private set; } = ArmyPortraitSource.None;
        public ProductionArmyOverviewModel Model { get; private set; }
        public bool IsOpen => this.gameObject.activeSelf;

        public event Action Closed;

        public static ProductionArmyOverview Create(Canvas rootCanvas, Sprite panelSprite)
        {
            if (rootCanvas == null) throw new ArgumentNullException(nameof(rootCanvas));

            var root = new GameObject("ProductionArmyOverview",
                typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster), typeof(Image));
            root.transform.SetParent(rootCanvas.transform, false);
            var rootRect = (RectTransform)root.transform;
            Stretch(rootRect, Vector2.zero, Vector2.one);
            var canvas = root.GetComponent<Canvas>();
            canvas.overrideSorting = true;
            canvas.sortingOrder = rootCanvas.sortingOrder + 100;

            // The shield is the modal: it swallows clicks meant for the panel and the map.
            var shield = root.GetComponent<Image>();
            shield.color = new Color(0f, 0f, 0f, 0.45f);
            shield.raycastTarget = true;

            var overview = root.AddComponent<ProductionArmyOverview>();
            overview.Build(panelSprite);
            root.SetActive(false);
            return overview;
        }

        void Build(Sprite panelSprite)
        {
            this.pane = new GameObject("OverviewPane", typeof(RectTransform), typeof(Image)).GetComponent<RectTransform>();
            this.pane.SetParent(this.transform, false);
            this.pane.anchorMin = this.pane.anchorMax = this.pane.pivot = new Vector2(0.5f, 0.5f);
            var background = this.pane.GetComponent<Image>();
            if (panelSprite != null)
            {
                background.sprite = panelSprite;
                background.type = Image.Type.Sliced;
                background.color = Color.white;
            }
            else
            {
                background.color = WismUiTheme.Classic.PanelBackground;
            }

            TitleText = AddText("ArmyTypeText", 30, new Vector2(0.05f, 0.86f), new Vector2(0.95f, 0.97f));

            Portrait = new GameObject("ArmyPortrait", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            Portrait.transform.SetParent(this.pane, false);
            Stretch(Portrait.rectTransform, new Vector2(0.2f, 0.37f), new Vector2(0.8f, 0.85f));
            Portrait.preserveAspect = true;
            Portrait.raycastTarget = false;

            PortraitNote = AddText("ArmyPortraitNote", 16, new Vector2(0.05f, 0.31f), new Vector2(0.95f, 0.37f));
            PortraitNote.color = WismUiTheme.Classic.MutedText;
            CityText = AddText("ProducingCityText", 22, new Vector2(0.05f, 0.22f), new Vector2(0.95f, 0.31f));
            MovesText = AddText("ArmyMovesText", 22, new Vector2(0.05f, 0.14f), new Vector2(0.5f, 0.22f));
            StrengthText = AddText("ArmyStrengthText", 22, new Vector2(0.5f, 0.14f), new Vector2(0.95f, 0.22f));

            OkButton = WismUiFactory.CreateButton(this.pane, "ArmyOverviewOkButton", "OK",
                "production.army-overview.ok", "production.army-overview.close", WismUiControlRole.Navigation, 50);
            Stretch((RectTransform)OkButton.transform, new Vector2(0.35f, 0.03f), new Vector2(0.65f, 0.12f));
            var label = OkButton.GetComponentInChildren<Text>(true);
            label.fontSize = 22;
            label.resizeTextForBestFit = true;
            label.resizeTextMinSize = 10;
            label.resizeTextMaxSize = 22;
            // OK is the only focus target: no automatic navigation out of the overview.
            OkButton.navigation = new Navigation { mode = Navigation.Mode.None };
            OkButton.onClick.AddListener(Dismiss);
        }

        Text AddText(string name, int size, Vector2 min, Vector2 max)
        {
            var text = WismUiFactory.CreateText(this.pane, name, string.Empty, size, TextAnchor.MiddleCenter);
            Stretch(text.rectTransform, min, max);
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Truncate;
            text.resizeTextForBestFit = true;
            text.resizeTextMinSize = 10;
            text.resizeTextMaxSize = size;
            return text;
        }

        public void Show(ProductionArmyOverviewModel model, Sprite portrait, ArmyPortraitSource source)
        {
            Model = model ?? throw new ArgumentNullException(nameof(model));
            PortraitSource = portrait == null ? ArmyPortraitSource.None : source;

            TitleText.text = model.ArmyDisplayName;
            CityText.text = "Produced in " + model.CityName;
            MovesText.text = "Move: " + model.Moves;
            StrengthText.text = "Strength: " + model.Strength;
            Portrait.sprite = portrait;
            Portrait.enabled = portrait != null;
            PortraitNote.text = PortraitSource == ArmyPortraitSource.Portrait ? string.Empty
                : PortraitSource == ArmyPortraitSource.MapSpriteFallback ? "No portrait art: map sprite shown"
                : "No artwork available";

            this.transform.SetAsLastSibling();
            this.gameObject.SetActive(true);
            FitToCanvas();
            this.openedFrame = Time.frameCount;
            EventSystem.current?.SetSelectedGameObject(OkButton.gameObject);
        }

        /// <summary>
        /// User dismissal (OK click, Enter/submit, Escape). Ignored on the frame the overview
        /// opened, so the input that opened it cannot also close it.
        /// </summary>
        public void Dismiss()
        {
            if (!IsOpen || Time.frameCount <= this.openedFrame) return;
            Close();
        }

        /// <summary>Programmatic cleanup: closes immediately, without the opening-frame guard.</summary>
        public void Close()
        {
            if (!IsOpen) return;
            this.gameObject.SetActive(false);
            var events = EventSystem.current;
            if (events != null && events.currentSelectedGameObject == OkButton.gameObject)
                events.SetSelectedGameObject(null);
            Closed?.Invoke();
        }

        void Update()
        {
            FitToCanvas();
            TrapFocus();
            if (WismUiInputAdapter.CancelPressedThisFrame() || WismUiInputAdapter.ItemPickerConfirmPressed())
                Dismiss();
        }

        void LateUpdate() => TrapFocus();

        // Keyboard focus never leaves the overview while it is open: anything else that
        // takes the selection (a click on the shield, another script) is undone.
        void TrapFocus()
        {
            var events = EventSystem.current;
            if (events == null || OkButton == null) return;
            var selected = events.currentSelectedGameObject;
            if (selected == null || !selected.transform.IsChildOf(this.transform))
                events.SetSelectedGameObject(OkButton.gameObject);
        }

        void FitToCanvas()
        {
            var area = ((RectTransform)this.transform).rect.size;
            if (area.x <= 0f || area.y <= 0f) return;
            this.pane.sizeDelta = new Vector2(
                Mathf.Min(PreferredWidth, area.x * 0.9f),
                Mathf.Min(PreferredHeight, area.y * 0.9f));
            this.pane.anchoredPosition = Vector2.zero;
        }

        static void Stretch(RectTransform rect, Vector2 min, Vector2 max)
        {
            rect.anchorMin = min;
            rect.anchorMax = max;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
        }
    }
}
