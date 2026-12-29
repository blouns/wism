using Assets.Scripts.Managers;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;

namespace Assets.Scripts.UI
{
    public class CityProduction : MonoBehaviour
    {
        [SerializeField]
        private Button[] armyButtons;

        [SerializeField]
        private Button prodButton;
        [SerializeField]
        private Button locButton;
        [SerializeField]
        private Button stopButton;
        [SerializeField]
        private Button exitButton;


        private UnityManager unityManager;
        private ArmyManager armyManager;
        private int armySelectedIndex;
        private City productionCity;
        private ProductionInfo[] productionInfos;
        private Player managementPlayer;
        private ProductionPanelMode panelMode;
        private ProductionManagementViewModel viewModel;
        private bool selectingDestination;
        private Text cityText;
        private Text statusText;
        private Text transitText;
        private RectTransform managementSummary;
        private RectTransform pickerContent;
        private float pickerHeight;
        private RectTransform jumpRow;
        private RectTransform routeHeader;
        private RectTransform routeViewport;
        private MinimapCityOverlay destinationOverlay;
        private Player productionPlayer;
        private Wism.Client.Core.Armies.ArmyInTraining displayedTraining;
        private CaptureProductionSelection captureSelection;
        private int optionHotkeyFrame = -1;
        private ProductionArmyOverview armyOverview;
        private MinimapCityOverlay vectorOverlay;
        private Func<City, int> vectorRouteDirections;
        private City shownVectorOrigin;
        private City shownVectorDestination;
        private readonly List<RaycastResult> optionHotkeyHits = new List<RaycastResult>();

        public void Update()
        {
            var index = ReadPressedOptionNumber(this.armyButtons == null ? 0 : this.armyButtons.Length) - 1;
            if (index >= 0)
            {
                TryActivateProductionOption(index);
            }
        }

        /// <summary>
        /// Activates the production option labelled <c>index + 1</c> exactly as a pointer
        /// click on that option would. Returns false, doing nothing, when the option is not
        /// displayed, not interactable, not reachable by a click (covered by a modal or
        /// overlay), when a text field has focus, or when an option was already activated
        /// by a key this frame.
        /// </summary>
        public bool TryActivateProductionOption(int index)
        {
            if (this.optionHotkeyFrame == Time.frameCount) return false;
            if (!CanActivateProductionOption(index)) return false;
            this.optionHotkeyFrame = Time.frameCount;
            this.armyButtons[index].onClick.Invoke();
            return true;
        }

        private bool CanActivateProductionOption(int index)
        {
            if (!this.isActiveAndEnabled || this.unityManager == null || this.productionCity == null ||
                this.armyButtons == null || this.productionInfos == null ||
                index < 0 || index >= this.armyButtons.Length || index >= this.productionInfos.Length)
            {
                return false;
            }

            var button = this.armyButtons[index];
            // IsActive covers both a hidden GameObject and a disabled Button component.
            if (button == null || !button.IsActive() || !button.IsInteractable())
            {
                return false;
            }

            if (AnotherSurfaceOwnsInput())
            {
                return false;
            }

            var events = EventSystem.current;
            if (events == null || TextEntryHasFocus(events))
            {
                return false;
            }

            // The key stands in for a click, so it is only live where a click would land:
            // any dialog, dock or overlay drawn over the option blocks it.
            var rect = (RectTransform)button.transform;
            var canvas = button.GetComponentInParent<Canvas>();
            var camera = canvas == null || canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            var point = RectTransformUtility.WorldToScreenPoint(camera, rect.TransformPoint(rect.rect.center));
            this.optionHotkeyHits.Clear();
            events.RaycastAll(new PointerEventData(events) { position = point }, this.optionHotkeyHits);
            if (this.optionHotkeyHits.Count == 0)
            {
                return false;
            }

            var top = this.optionHotkeyHits[0].gameObject.transform;
            return top == button.transform || top.IsChildOf(button.transform);
        }

        // Explicit modal ownership. Any of these owns keyboard input even when it does not
        // cover the option, so the raycast check below is only an additional guard.
        private bool AnotherSurfaceOwnsInput()
        {
            var input = this.unityManager.InputManager;
            if (input != null && input.InputMode != InputMode.UI &&
                !(this.selectingDestination && input.InputMode == InputMode.Game))
            {
                return true;
            }

            if (IsArmyOverviewOpen)
            {
                return true;
            }

            var menu = this.unityManager.GameMenu;
            if (menu != null && menu.IsOpen)
            {
                return true;
            }

            var campaign = this.unityManager.CampaignPresentation;
            if (campaign != null && campaign.IsOpen)
            {
                return true;
            }

            foreach (var prompt in FindObjectsByType<YesNoBox>(FindObjectsSortMode.None))
            {
                if (IsShowing(prompt.GetComponent<CanvasGroup>())) return true;
            }

            foreach (var prompt in FindObjectsByType<SolicitInput>(FindObjectsSortMode.None))
            {
                if (IsShowing(prompt.GetComponent<CanvasGroup>())) return true;
            }

            // These dialogs show by activating their GameObject.
            return FindAnyObjectByType<SaveLoadPicker>() != null ||
                FindAnyObjectByType<ArmyPicker>() != null ||
                FindAnyObjectByType<ItemPicker>() != null ||
                FindAnyObjectByType<WarPanel>() != null ||
                FindAnyObjectByType<HeroControlsView>() != null ||
                FindAnyObjectByType<PlayerControlView>() != null;
        }

        private static bool IsShowing(CanvasGroup group)
        {
            return group != null && group.alpha > 0f && group.blocksRaycasts;
        }

        // Cheap per-frame check: never pull keyboard focus away from a text field.
        private static bool SelectedObjectIsTextEntry(EventSystem events)
        {
            var selected = events != null ? events.currentSelectedGameObject : null;
            return selected != null && (selected.GetComponent<InputField>() != null ||
                selected.GetComponent("TMP_InputField") != null);
        }

        private static bool TextEntryHasFocus(EventSystem events)
        {
            if (SelectedObjectIsTextEntry(events))
            {
                return true;
            }

            foreach (var field in FindObjectsByType<InputField>(FindObjectsSortMode.None))
            {
                if (field.isFocused) return true;
            }

            return false;
        }

        // Returns the 1-based option number pressed this frame on the top row or the
        // numpad, or 0. Only the lowest number counts when several go down together.
        private static int ReadPressedOptionNumber(int optionCount)
        {
            for (var number = 1; number <= optionCount && number <= 9; number++)
            {
                if (Input.GetKeyDown(KeyCode.Alpha0 + number) || Input.GetKeyDown(KeyCode.Keypad0 + number))
                {
                    return number;
                }
#if ENABLE_INPUT_SYSTEM
                var keyboard = Keyboard.current;
                if (keyboard != null &&
                    (keyboard[Key.Digit1 + (number - 1)].wasPressedThisFrame ||
                     keyboard[Key.Numpad1 + (number - 1)].wasPressedThisFrame))
                {
                    return number;
                }
#endif
            }

            return 0;
        }

        public bool IsArmyOverviewOpen => this.armyOverview != null && this.armyOverview.IsOpen;

        public ProductionArmyOverview ArmyOverview => this.armyOverview;

        /// <summary>
        /// Opens the army overview for the option labelled <c>index + 1</c>. Read-only: it
        /// never selects, starts, stops or re-routes production. Returns false when that
        /// option is not available to a click.
        /// </summary>
        public bool OpenArmyOverview(int index)
        {
            if (IsArmyOverviewOpen || !CanActivateProductionOption(index))
            {
                return false;
            }

            var production = this.productionInfos[index];
            var armyInfo = ModFactory.FindArmyInfo(production.ArmyInfoName);
            if (armyInfo == null)
            {
                return false;
            }

            if (this.armyOverview == null)
            {
                var canvas = GetComponentInParent<Canvas>();
                if (canvas == null) return false;
                var background = GetComponent<Image>();
                this.armyOverview = ProductionArmyOverview.Create(canvas.rootCanvas, background != null ? background.sprite : null);
                this.armyOverview.Closed += OnArmyOverviewClosed;
            }

            var portrait = ResolveArmyPortrait(armyInfo, out var source);
            // Move and Strength are this city's production values: what an army built here gets.
            this.armyOverview.Show(
                new ProductionArmyOverviewModel(
                    armyInfo.ShortName,
                    armyInfo.DisplayName,
                    this.productionCity.DisplayName,
                    production.Moves,
                    production.Strength),
                portrait,
                source);
            ResetDoubleClicks();
            return true;
        }

        public void CloseArmyOverview()
        {
            if (IsArmyOverviewOpen)
            {
                this.armyOverview.Close();
            }
        }

        private void OnArmyOverviewClosed()
        {
            ResetDoubleClicks();

            if (this.isActiveAndEnabled && this.armyButtons != null &&
                this.armySelectedIndex >= 0 && this.armySelectedIndex < this.armyButtons.Length)
            {
                this.armyButtons[this.armySelectedIndex].Select();
            }
        }

        private static void ResetDoubleClicks() => ProductionOptionDoubleClick.ResetAll();

        private Sprite ResolveArmyPortrait(ArmyInfo armyInfo, out ArmyPortraitSource source)
        {
            var portrait = Resources.Load<Sprite>(ProductionArmyOverview.PortraitResourceFolder + armyInfo.ShortName);
            if (portrait != null)
            {
                source = ArmyPortraitSource.Portrait;
                return portrait;
            }

            var clan = (this.productionPlayer ?? Game.Current.GetCurrentPlayer()).Clan;
            GameObject armyPrefab = null;
            try
            {
                if (this.armyManager != null) armyPrefab = this.armyManager.FindGameObjectKind(clan, armyInfo);
            }
            catch (KeyNotFoundException)
            {
                // Modded or new army types may have no clan artwork yet.
            }
            var renderer = armyPrefab != null ? armyPrefab.GetComponent<SpriteRenderer>() : null;
            var mapSprite = ArmyManager.ResolveSprite(clan, armyInfo.ShortName, renderer != null ? renderer.sprite : null);
            source = mapSprite != null ? ArmyPortraitSource.MapSpriteFallback : ArmyPortraitSource.None;
            return mapSprite;
        }

        /// <summary>The city the selected city's current production is vectored to, or null.</summary>
        public City OutgoingVectorDestination => VectorDestinationOf(this.productionCity);

        private static City VectorDestinationOf(City city)
        {
            var destination = city?.Barracks?.ArmyInTraining?.DestinationCity;
            return destination == null || destination == city ? null : destination;
        }

        private static string TurnsRemainingText(City city)
        {
            var barracks = city?.Barracks;
            if (barracks == null || !barracks.ProducingArmy()) return "None";
            return barracks.ArmyInTraining.TurnsToProduce + "t" + (VectorDestinationOf(city) != null ? " - Loc" : string.Empty);
        }

        // Origin yellow / destination white outlines on the main minimap while this panel is
        // open, through the overlay's existing RouteDirections channel (bit 2 = yellow,
        // bit 1 = white). Evaluated live, so a new, changed or removed vector shows at once.
        private int VectorRouteDirections(City city)
        {
            var destination = VectorDestinationOf(this.productionCity);
            if (destination == null || city == null) return 0;
            return (city == this.productionCity ? 2 : 0) | (city == destination ? 1 : 0);
        }

        private void ShowVectorPresentation()
        {
            if (this.productionCity == null) return;
            if (this.vectorOverlay == null)
            {
                this.vectorOverlay = UnityUtilities.GameObjectHardFind("Minimap")?.GetComponentInChildren<MinimapCityOverlay>(true);
            }

            if (this.vectorOverlay != null)
            {
                if (this.vectorRouteDirections == null) this.vectorRouteDirections = VectorRouteDirections;
                var destination = VectorDestinationOf(this.productionCity);
                if (this.vectorOverlay.RouteDirections != this.vectorRouteDirections ||
                    this.shownVectorOrigin != this.productionCity || this.shownVectorDestination != destination)
                {
                    this.vectorOverlay.RouteDirections = this.vectorRouteDirections;
                    this.shownVectorOrigin = this.productionCity;
                    this.shownVectorDestination = destination;
                    this.vectorOverlay.Refresh();
                }
            }

            var turns = this.pickerContent != null ? this.pickerContent.Find("TurnsRemainingText") : null;
            var turnsText = turns != null ? turns.GetComponent<Text>() : null;
            var expected = TurnsRemainingText(this.productionCity);
            if (turnsText != null && turnsText.text != expected) turnsText.text = expected;
        }

        private void ClearVectorPresentation()
        {
            this.shownVectorOrigin = this.shownVectorDestination = null;
            if (this.vectorOverlay == null || this.vectorRouteDirections == null) return;
            // Only remove our own outlines; never clear another surface's route display.
            if (this.vectorOverlay.RouteDirections == this.vectorRouteDirections)
            {
                this.vectorOverlay.RouteDirections = null;
                this.vectorOverlay.Refresh();
            }
        }

        public void LateUpdate()
        {
            if (!RevalidateReport()) return;
            if (this.productionCity != null && !this.selectingDestination &&
                this.unityManager.ProductionMode == ProductionMode.CitySelected &&
                this.productionCity.Barracks.ArmyInTraining != this.displayedTraining)
                InitializeProduction();
            ShowVectorPresentation();
            FitPickerToPanel();
            if (this.armyButtons != null &&
                this.armySelectedIndex >= 0 &&
                this.armySelectedIndex < this.armyButtons.Length &&
                !IsArmyOverviewOpen &&
                !SelectedObjectIsTextEntry(EventSystem.current))
            {
                this.armyButtons[this.armySelectedIndex].Select();
            }
        }

        public void Initialize(UnityManager unityManager, City city)
        {
            InitializeCapturedCity(unityManager, city, null);
        }

        internal void InitializeCapturedCity(UnityManager unityManager, City city, CaptureProductionSelection selection)
        {
            if (unityManager is null)
            {
                throw new ArgumentNullException(nameof(unityManager));
            }

            if (city is null)
            {
                throw new ArgumentNullException(nameof(city));
            }

            this.captureSelection = selection;
            this.productionCity = city;
            this.productionPlayer = city.Player;
            this.unityManager = unityManager;
            this.armyManager = unityManager.GetComponent<ArmyManager>();
            this.armySelectedIndex = -1;
            this.managementPlayer = null;
            this.panelMode = ProductionPanelMode.SingleCity;
            this.selectingDestination = false;

            InitializeProduction();
        }

        public void InitializeManagement(UnityManager unityManager, Player player, City selectedCity = null)
        {
            if (unityManager is null)
            {
                throw new ArgumentNullException(nameof(unityManager));
            }

            if (player is null)
            {
                throw new ArgumentNullException(nameof(player));
            }

            this.unityManager = unityManager;
            this.armyManager = unityManager.GetComponent<ArmyManager>();
            this.armySelectedIndex = -1;
            this.captureSelection = null;
            this.managementPlayer = player;
            this.productionPlayer = player;
            this.panelMode = ProductionPanelMode.Management;
            this.selectingDestination = false;
            this.productionCity = selectedCity ?? player.Capitol ?? player.GetCities()[0];

            InitializeProduction();
        }

        private void InitializeProduction()
        {
            CloseArmyOverview();
            CancelDestination();
            EnsurePickerLayout();
            this.transform.SetAsLastSibling();
            EnsureInteractionContracts();
            SetInitialButtonState();

            this.viewModel = this.panelMode == ProductionPanelMode.Management
                ? ProductionPanelViewModelBuilder.BuildManagement(this.managementPlayer, this.productionCity)
                : ProductionPanelViewModelBuilder.BuildSingleCity(this.productionCity);
            this.productionCity = this.viewModel.SelectedCity.City;
            EnsureDynamicControls();
            RefreshDynamicControls();

            var barracks = this.productionCity.Barracks;

            // Unpack the army infos for each production slot
            this.productionInfos = barracks.GetProductionKinds().ToArray();
            for (int i = 0; i < this.productionInfos.Length; i++)
            {
                InitializeProductionSlot(i);
            }

            InitializeCurrentProduction();
            ShowVectorPresentation();
            this.unityManager.InputManager.SetInputMode(InputMode.UI);
        }

        private void InitializeCurrentProduction()
        {
            this.displayedTraining = this.productionCity.Barracks.ArmyInTraining;
            string turnsRemainingString = TurnsRemainingText(this.productionCity);

            var barracks = this.productionCity.Barracks;
            if (barracks.ProducingArmy())
            {
                // Set image
                SetArmyImageOnGameObject(
                    Game.Current.GetCurrentPlayer().Clan,
                    barracks.ArmyInTraining.ArmyInfo,
                    "CurrentArmyKind");
                var currentArmyKind = this.pickerContent.Find("CurrentArmyKind");
                if (currentArmyKind != null)
                {
                    currentArmyKind.gameObject.SetActive(true);
                }
            }
            else
            {
                var currentArmyKind = this.pickerContent.Find("CurrentArmyKind");
                if (currentArmyKind != null)
                {
                    currentArmyKind.gameObject.SetActive(false);
                }
            }

            // Set turns remaining text
            var turnsRemaining = this.pickerContent.Find("TurnsRemainingText");
            if (turnsRemaining != null)
            {
                var turnsText = turnsRemaining.GetComponent<Text>();
                turnsText.text = turnsRemainingString;
            }
        }

        private void SetArmyImageOnGameObject(Clan clan, ArmyInfo info, string gameObjectName)
        {
            var imageTransform = this.pickerContent.Find(gameObjectName);
            if (imageTransform == null)
            {
                return;
            }

            var armyPrefab = this.armyManager.FindGameObjectKind(clan, info);
            SpriteRenderer spriteRenderer = armyPrefab.GetComponent<SpriteRenderer>();
            var image = imageTransform.GetComponent<Image>();
            image.sprite = ArmyManager.ResolveSprite(clan, info.ShortName, spriteRenderer.sprite);
        }

        private void SetInitialButtonState()
        {
            this.prodButton.interactable = false;
            this.locButton.interactable = false;
            // No choice is pending here, even if the panel switched views in the middle of one. The panel can
            // still be inactive while it is being opened.
            this.locButton.GetComponentInChildren<Text>(true).text = "Loc";
            this.stopButton.interactable = this.productionCity != null && this.productionCity.Barracks.ProducingArmy();
            this.exitButton.interactable = true;
            ClearProduction();
        }

        private void InitializeProductionSlot(int index)
        {
            if (this.armyButtons == null || index >= this.armyButtons.Length)
            {
                return;
            }

            ArmyInfo armyInfo = ModFactory.FindArmyInfo(this.productionInfos[index].ArmyInfoName);

            // Set image
            var clan = Game.Current.GetCurrentPlayer().Clan;
            var armyPrefab = this.armyManager.FindGameObjectKind(clan, armyInfo);
            SpriteRenderer spriteRenderer = armyPrefab.GetComponent<SpriteRenderer>();
            var image = this.armyButtons[index].gameObject.transform.Find("ArmyKind")
                .GetComponent<Image>();
            image.sprite = ArmyManager.ResolveSprite(clan, armyInfo.ShortName, spriteRenderer.sprite);

            // Set production info
            Text productionText = this.armyButtons[index].gameObject.transform.Find("ArmyInfo")
                .GetComponent<Text>();
            productionText.text = $"{this.productionInfos[index].TurnsToProduce}t / {this.productionInfos[index].Upkeep}gp";

            this.armyButtons[index].gameObject.SetActive(true);
        }

        private void ClearProduction()
        {
            if (this.armyButtons == null)
            {
                return;
            }

            for (int i = 0; i < this.armyButtons.Length; i++)
            {
                this.armyButtons[i].gameObject.SetActive(false);
            }
        }

        public void OnArmy1Click()
        {
            this.armySelectedIndex = 0;
            EnableProduction();
        }

        public void OnArmy2Click()
        {
            this.armySelectedIndex = 1;
            EnableProduction();
        }

        public void OnArmy3Click()
        {
            this.armySelectedIndex = 2;
            EnableProduction();
        }

        public void OnArmy4Click()
        {
            this.armySelectedIndex = 3;
            EnableProduction();
        }

        public void OnProdClick()
        {
            if (this.armySelectedIndex < 0 || this.productionInfos == null ||
                this.armySelectedIndex >= this.productionInfos.Length || !this.prodButton.interactable)
            {
                return;
            }
            if (StartProduction()) OnExitClick();
        }

        private ArmyInfo SelectedArmy => this.productionInfos != null && this.armySelectedIndex >= 0 &&
            this.armySelectedIndex < this.productionInfos.Length
            ? ModFactory.FindArmyInfo(this.productionInfos[this.armySelectedIndex].ArmyInfoName) : null;

        private bool StartProduction(City destinationCity = null)
        {
            var armyInfo = SelectedArmy;
            if (this.productionCity.Player != this.productionPlayer ||
                this.productionPlayer != Game.Current.GetCurrentPlayer() ||
                Game.Current.GameState == GameState.GameOver ||
                !this.productionCity.Barracks.CanStartProduction(armyInfo, destinationCity))
            {
                SetStatus("Production unavailable at this destination.");
                return false;
            }

            Debug.Log($"Starting production of {armyInfo.DisplayName}" +
                $" on {this.productionCity}" +
                $" to {(destinationCity == null ? this.productionCity : destinationCity)}");

            this.unityManager.GameManager
                .StartProduction(this.productionCity, armyInfo, destinationCity);
            return true;
        }

        public void OnLocClick()
        {
            if (this.selectingDestination) { CancelDestination(); return; }
            if (!Barracks.CanVectorArmy(SelectedArmy)) return;
            if (this.armySelectedIndex < 0)
            {
                SetStatus("Choose an army first.");
                return;
            }

            if (Game.Current.GetCurrentPlayer().GetCities().Count <= 1)
            {
                SetStatus("No other owned city can receive production.");
                return;
            }

            this.selectingDestination = true;
            this.destinationOverlay = UnityUtilities.GameObjectHardFind("Minimap")?.GetComponentInChildren<MinimapCityOverlay>();
            if (this.destinationOverlay != null)
            {
                this.destinationOverlay.ColorOverride = DestinationColor;
                this.destinationOverlay.Refresh();
            }
            this.locButton.GetComponentInChildren<Text>().text = "Back";
            SetProductionMode(ProductionMode.SelectDestination);
            this.unityManager.InputManager.SetInputMode(InputMode.Game);
            SetStatus("Choose a destination city.");
        }

        public void SelectDestination(City destinationCity)
        {
            if (!this.selectingDestination)
            {
                return;
            }

            if (!ProductionPanelEntryPolicy.IsOwnedCity(destinationCity, Game.Current.GetCurrentPlayer()?.Clan))
            {
                SetStatus("Choose an owned destination city.");
                return;
            }

            if (!StartProduction(destinationCity == this.productionCity ? null : destinationCity)) return;
            CancelDestination();
            RefreshAfterMutation();
        }

        public Color32 DestinationColor(City city)
        {
            if (city == null || city.Player != this.productionPlayer || city.Tile?.City != city)
                return new Color32(128, 128, 128, 255);
            if (city == this.productionCity) return Color.yellow;
            return this.productionCity.Barracks.CanRouteProductionTo(SelectedArmy, city) ? Color.white : Color.red;
        }

        public void CancelDestination()
        {
            ClearDestinationOverlay();
            if (!this.selectingDestination) return;
            this.selectingDestination = false;
            this.locButton.GetComponentInChildren<Text>().text = "Loc";
            SetProductionMode(ProductionMode.CitySelected);
            this.unityManager.InputManager.SetInputMode(InputMode.UI);
            SetStatus(string.Empty);
        }

        private void ClearDestinationOverlay()
        {
            if (this.destinationOverlay == null) return;
            if (this.destinationOverlay.ColorOverride == DestinationColor)
                this.destinationOverlay.ColorOverride = null;
            this.destinationOverlay.Refresh();
            this.destinationOverlay = null;
        }

        private void OnDisable()
        {
            CloseArmyOverview();
            CancelDestination();
            ClearVectorPresentation();
            this.captureSelection = null;
        }

        private void SetProductionMode(ProductionMode mode)
        {
            this.unityManager.SetCaptureProductionMode(mode, this.captureSelection);
            if (mode == ProductionMode.None)
                this.captureSelection = null;
        }

        public void OnStopClick()
        {
            CancelDestination();
            Debug.Log($"Stopping production on {this.productionCity}");
            this.unityManager.GameManager
                .StopProduction(this.productionCity);

            DisableProduction();
            RefreshAfterMutation();
        }

        public void OnExitClick()
        {
            CancelDestination();
            this.armySelectedIndex = -1;
            this.selectingDestination = false;
            this.unityManager.InputManager.SetInputMode(InputMode.Game);
            SetProductionMode(ProductionMode.None);
            this.gameObject.SetActive(false);
        }

        private void EnableProduction()
        {
            CancelDestination();
            this.prodButton.interactable = true;
            this.locButton.interactable = Barracks.CanVectorArmy(SelectedArmy) &&
                Game.Current.GetCurrentPlayer().GetCities().Count > 1;
        }

        private void DisableProduction()
        {
            this.prodButton.interactable = false;
            this.locButton.interactable = false;
        }

        public void OnNextCityClick()
        {
            MoveManagementSelection(1);
        }

        public void OnPreviousCityClick()
        {
            MoveManagementSelection(-1);
        }

        public ProductionPanelMode GetPanelMode()
        {
            return this.panelMode;
        }

        public ProductionManagementViewModel GetViewModel()
        {
            return this.viewModel;
        }

        public bool IsSelectingDestination()
        {
            return this.selectingDestination;
        }

        private void MoveManagementSelection(int delta)
        {
            if (this.panelMode != ProductionPanelMode.Management || this.viewModel == null || this.viewModel.Cities.Count == 0)
            {
                return;
            }

            var count = this.viewModel.Cities.Count;
            var nextIndex = (this.viewModel.SelectedCityIndex + delta + count) % count;
            this.productionCity = this.viewModel.Cities[nextIndex].City;
            this.armySelectedIndex = -1;
            InitializeProduction();
        }

        private void RefreshAfterMutation()
        {
            InitializeProduction();
        }

        private void EnsureDynamicControls()
        {
            // Both entry points reuse this component, but management chrome must never cover the picker.
            bool management = this.panelMode == ProductionPanelMode.Management;
            if (this.managementSummary != null)
            {
                this.managementSummary.gameObject.SetActive(management);
            }

            if (!management)
            {
                return;
            }

            if (this.managementSummary != null)
            {
                return;
            }

            var panel = WismUiFactory.CreateVerticalPanel(this.transform, "WismProductionPanelSummary");
            this.managementSummary = panel;
            var panelRect = panel.GetComponent<RectTransform>();
            panelRect.anchorMin = new Vector2(0f, 1f);
            panelRect.anchorMax = new Vector2(1f, 1f);
            panelRect.pivot = new Vector2(0.5f, 0f);
            panelRect.anchoredPosition = Vector2.zero;
            panelRect.sizeDelta = new Vector2(0f, 44f);
            var background = panel.GetComponent<Image>();
            background.sprite = GetComponent<Image>().sprite;
            background.color = Color.white;
            var layout = panel.GetComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(8, 8, 4, 4);
            layout.spacing = 4f;
            layout.childControlHeight = true;

            var row = WismUiFactory.CreateRow(panel, "ProductionNavigationRow");
            ConfigureManagementRow(row);
            var previous = CreateManagementButton(
                row,
                "PreviousProductionCityButton",
                "Prev",
                "owned-production.previous-city",
                "production.management.previous",
                WismUiControlRole.Navigation,
                10);
            previous.onClick.AddListener(OnPreviousCityClick);
            this.cityText = CreateManagementText(row, "ProductionCityText", flexible: true);
            this.statusText = CreateManagementText(row, "ProductionStatusText", flexible: false);
            var next = CreateManagementButton(
                row,
                "NextProductionCityButton",
                "Next",
                "owned-production.next-city",
                "production.management.next",
                WismUiControlRole.Navigation,
                10);
            next.onClick.AddListener(OnNextCityClick);

            // Units already travelling, kept apart from the city's current production line.
            var transitRow = WismUiFactory.CreateRow(panel, "ProductionTransitRow");
            ConfigureManagementRow(transitRow);
            transitRow.GetComponent<LayoutElement>().minHeight = TransitRowHeight;
            transitRow.GetComponent<LayoutElement>().preferredHeight = TransitRowHeight;
            this.transitText = CreateManagementText(transitRow, "ProductionTransitText", flexible: true);
            this.transitText.horizontalOverflow = HorizontalWrapMode.Wrap;
            this.transitText.resizeTextForBestFit = true;
            this.transitText.resizeTextMinSize = 10;

            this.routeHeader = WismUiFactory.CreateRow(panel, "ProductionRouteHeader");
            ConfigureManagementRow(this.routeHeader);
            this.routeHeader.GetComponent<LayoutElement>().minHeight = 24;
            this.routeHeader.GetComponent<LayoutElement>().preferredHeight = 24;
            foreach (var heading in new[] { "City", "Training", "2+ turns", "1 turn", "Waiting" })
            {
                var cell = CreateRouteText(this.routeHeader, heading, heading);
                if (heading.Contains("+")) cell.gameObject.AddComponent<ReadablePlus>();
            }

            this.routeViewport = new GameObject("ProductionRouteViewport", typeof(RectTransform), typeof(Image),
                typeof(RectMask2D), typeof(ScrollRect), typeof(LayoutElement)).GetComponent<RectTransform>();
            this.routeViewport.SetParent(panel, false);
            this.routeViewport.GetComponent<Image>().color = new Color32(128, 128, 128, 255);
            this.jumpRow = new GameObject("ProductionJumpRow", typeof(RectTransform), typeof(VerticalLayoutGroup)).GetComponent<RectTransform>();
            this.jumpRow.SetParent(this.routeViewport, false);
            this.jumpRow.anchorMin = Vector2.up;
            this.jumpRow.anchorMax = Vector2.one;
            this.jumpRow.pivot = Vector2.up;
            this.jumpRow.offsetMin = this.jumpRow.offsetMax = Vector2.zero;
            this.jumpRow.offsetMax = new Vector2(-16, 0);
            var routesLayout = this.jumpRow.GetComponent<VerticalLayoutGroup>();
            routesLayout.spacing = 4;
            routesLayout.childControlHeight = routesLayout.childControlWidth = true;
            routesLayout.childForceExpandHeight = false;
            var scrolling = this.routeViewport.GetComponent<ScrollRect>();
            scrolling.viewport = this.routeViewport;
            scrolling.content = this.jumpRow;
            scrolling.horizontal = false;
            scrolling.movementType = ScrollRect.MovementType.Clamped;
            scrolling.scrollSensitivity = 32;
            var barRect = new GameObject("ProductionRouteScrollbar", typeof(RectTransform), typeof(Image), typeof(Scrollbar))
                .GetComponent<RectTransform>();
            barRect.SetParent(this.routeViewport, false);
            barRect.anchorMin = new Vector2(1, 0); barRect.anchorMax = Vector2.one;
            barRect.offsetMin = new Vector2(-14, 0); barRect.offsetMax = Vector2.zero;
            barRect.GetComponent<Image>().color = new Color32(65, 65, 65, 255);
            var handle = new GameObject("Handle", typeof(RectTransform), typeof(Image)).GetComponent<RectTransform>();
            handle.SetParent(barRect, false);
            handle.anchorMin = Vector2.zero; handle.anchorMax = Vector2.one;
            handle.offsetMin = handle.offsetMax = Vector2.zero;
            var handleImage = handle.GetComponent<Image>();
            handleImage.color = new Color32(200, 200, 200, 255);
            var scrollbar = barRect.GetComponent<Scrollbar>();
            scrollbar.handleRect = handle; scrollbar.targetGraphic = handleImage;
            scrollbar.direction = Scrollbar.Direction.BottomToTop;
            scrolling.verticalScrollbar = scrollbar;
            scrolling.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            this.routeHeader.GetComponent<HorizontalLayoutGroup>().padding.right = 16;

        }

        private static void ConfigureManagementRow(RectTransform row)
        {
            var layout = row.GetComponent<HorizontalLayoutGroup>();
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandHeight = true;
            var size = row.gameObject.AddComponent<LayoutElement>();
            size.minHeight = size.preferredHeight = 36f;
        }

        private Text CreateManagementText(Transform parent, string name, bool flexible)
        {
            var text = WismUiFactory.CreateText(parent, name, string.Empty, 22);
            var original = this.exitButton.GetComponentInChildren<Text>(true);
            text.font = original.font;
            text.color = original.color;
            text.resizeTextForBestFit = true;
            text.resizeTextMinSize = 14;
            text.resizeTextMaxSize = 22;
            var layout = text.gameObject.AddComponent<LayoutElement>();
            layout.minWidth = 120f;
            layout.preferredWidth = flexible ? 320f : 180f;
            layout.flexibleWidth = flexible ? 1f : 0f;
            return text;
        }

        private Button CreateManagementButton(Transform parent, string name, string label,
            string semanticId, string actionId, WismUiControlRole role, int priority)
        {
            var button = Instantiate(this.exitButton, parent, false);
            button.name = name;
            // Cloning the classic control preserves its sprites/font, but never its Exit callback.
            button.onClick = new Button.ButtonClickedEvent();
            var text = button.GetComponentInChildren<Text>(true);
            text.text = label;
            text.resizeTextForBestFit = true;
            text.resizeTextMinSize = 14;
            text.resizeTextMaxSize = 22;
            EnsureButtonContract(button, semanticId, actionId, role, priority);
            var layout = button.GetComponent<LayoutElement>();
            layout.minWidth = 80f;
            layout.preferredWidth = parent == this.jumpRow ? 180f : 96f;
            layout.flexibleWidth = parent == this.jumpRow ? 1f : 0f;
            return button;
        }

        private void EnsurePickerLayout()
        {
            if (this.pickerContent != null)
            {
                return;
            }

            var panel = (RectTransform)this.transform;
            this.pickerHeight = panel.rect.height;
            var children = new List<Transform>();
            foreach (Transform child in panel) children.Add(child);
            this.pickerContent = new GameObject("ClassicProductionPicker", typeof(RectTransform)).GetComponent<RectTransform>();
            this.pickerContent.SetParent(panel, false);
            this.pickerContent.anchorMin = this.pickerContent.anchorMax = new Vector2(0.5f, 0.5f);
            this.pickerContent.sizeDelta = new Vector2(1360f, this.pickerHeight);
            foreach (var child in children) child.SetParent(this.pickerContent, false);
            FitPickerToPanel();
        }

        private void FitPickerToPanel()
        {
            if (this.pickerContent == null) return;
            var panel = (RectTransform)this.transform;
            // Preserve the authored composition on wide windows; fit the complete strip on narrow ones.
            float scale = Mathf.Clamp(panel.rect.width / this.pickerContent.sizeDelta.x, 0.01f, 1f);
            this.pickerContent.localScale = Vector3.one * scale;
            float height = this.pickerHeight * scale;
            panel.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);
            panel.anchoredPosition = new Vector2(panel.anchoredPosition.x, height * panel.pivot.y);
        }

        private void EnsureInteractionContracts()
        {
            var surfaceId = this.panelMode == ProductionPanelMode.Management
                ? "owned-cities-production"
                : "single-city-production";
            WismUiSurface.Ensure(
                this.gameObject,
                surfaceId,
                WismUiControlState.Normal,
                WismUiControlState.Selected,
                WismUiControlState.Disabled,
                WismUiControlState.Busy);

            EnsureButtonContract(this.prodButton, surfaceId + ".produce", "production.start", WismUiControlRole.Command, 30);
            EnsureButtonContract(this.locButton, surfaceId + ".destination", "production.choose-destination", WismUiControlRole.Command, 30);
            EnsureButtonContract(this.stopButton, surfaceId + ".stop", "production.stop", WismUiControlRole.Command, 30);
            EnsureButtonContract(this.exitButton, surfaceId + ".exit", "production.close", WismUiControlRole.Navigation, 40);

            if (this.armyButtons == null)
            {
                return;
            }

            for (var i = 0; i < this.armyButtons.Length; i++)
            {
                EnsureButtonContract(
                    this.armyButtons[i],
                    $"{surfaceId}.army-{i + 1}",
                    "production.select-army",
                    WismUiControlRole.Selection,
                    20);
                if (this.armyButtons[i] == null) continue;
                var doubleClick = this.armyButtons[i].GetComponent<ProductionOptionDoubleClick>() ??
                    this.armyButtons[i].gameObject.AddComponent<ProductionOptionDoubleClick>();
                var option = i;
                // Assign, never add, so re-initializing cannot stack handlers.
                doubleClick.DoubleClicked = () => OpenArmyOverview(option);
            }
        }

        private static void EnsureButtonContract(
            Button button,
            string semanticId,
            string actionId,
            WismUiControlRole role,
            int priority)
        {
            if (button == null)
            {
                return;
            }

            WismHitTargetPolicy.Apply(button.gameObject);
            WismUiControl.Ensure(button.gameObject, semanticId, role, actionId, priority);
        }

        private void RefreshDynamicControls()
        {
            if (this.viewModel == null || this.cityText == null)
            {
                return;
            }

            var selected = this.viewModel.SelectedCity;
            this.cityText.text = $"{selected.CityName}: {(selected.IsIdle ? "Idle" : selected.CurrentArmyName)}";

            RefreshTransit(selected);
            RefreshJumpControls(selected);
            SetStatus(this.selectingDestination ? "Choose a destination city." : BuildStatusText(selected));
        }

        private void SelectManagementCity(City city)
        {
            // Only cities listed in this report are navigable; a vector that now points at a
            // city the player no longer owns must not open that city in the owned report.
            RevalidateReport();
            if (city == null || this.panelMode != ProductionPanelMode.Management ||
                !this.gameObject.activeSelf || !IsReportCity(city))
            {
                return;
            }

            this.panelMode = ProductionPanelMode.Management;
            this.productionCity = city;
            this.armySelectedIndex = -1;
            InitializeProduction();
        }

        private void RefreshJumpControls(ProductionCityViewModel selected)
        {
            foreach (Transform child in this.jumpRow) { child.gameObject.SetActive(false); Destroy(child.gameObject); }
            float height = 0;
            for (int i = 0; i < selected.OutgoingRoutes.Count; i++)
                height += CreateRouteRow(selected.OutgoingRoutes[i], false, i) + 4;
            for (int i = 0; i < selected.IncomingSources.Count; i++)
                height += CreateRouteRow(selected.IncomingSources[i], true, i) + 4;
            bool hasRoutes = height > 0;
            height = Mathf.Max(0, height - 4);
            this.routeHeader.gameObject.SetActive(hasRoutes);
            this.routeViewport.gameObject.SetActive(hasRoutes);
            this.jumpRow.sizeDelta = new Vector2(0, height);
            var viewportSize = this.routeViewport.GetComponent<LayoutElement>();
            viewportSize.minHeight = viewportSize.preferredHeight = Mathf.Min(240, height);
            float transit = this.transitText != null && this.transitText.transform.parent.gameObject.activeSelf ? TransitRowHeight + 4 : 0;
            this.managementSummary.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical,
                (hasRoutes ? 76 + Mathf.Min(240, height) : 44) + transit);
            this.routeViewport.GetComponent<ScrollRect>().verticalNormalizedPosition = 1;
        }

        private float CreateRouteRow(ProductionRouteViewModel route, bool incoming, int index)
        {
            var row = WismUiFactory.CreateRow(this.jumpRow, (incoming ? "IncomingRoute" : "OutgoingRoute") + index);
            ConfigureManagementRow(row);
            var destination = incoming ? route.SourceCity : route.DestinationCity;
            var name = incoming ? $"SourceProductionCityButton{index + 1}" :
                index == 0 ? "DestinationProductionCityButton" : $"DestinationProductionCityButton{index + 1}";
            var button = CreateManagementButton(row, name, (incoming ? "From " : "To ") + destination.DisplayName,
                "owned-production.route", "production.management.route", WismUiControlRole.Navigation, 20);
            button.onClick.AddListener(() => SelectManagementCity(destination));
            // Enabled only when the arrow leads to another city in this report.
            button.interactable = destination != this.productionCity && IsReportCity(destination);
            var buttonLayout = button.GetComponent<LayoutElement>();
            buttonLayout.minWidth = 80; buttonLayout.preferredWidth = 180; buttonLayout.flexibleWidth = 1;
            var training = route.Training == null ? "Idle" : $"{route.Training.ArmyDisplayName}\n{route.Training.TurnsRemaining}t";
            var cells = new[] { training, TransitText(route, 2), TransitText(route, 1), TransitText(route, 0) };
            for (int i = 0; i < cells.Length; i++) CreateRouteText(row, "RouteValue" + i, cells[i]);
            float height = Mathf.Max(40, cells.Max(value => value.Split('\n').Length) * 20);
            row.GetComponent<LayoutElement>().minHeight = row.GetComponent<LayoutElement>().preferredHeight = height;
            return height;
        }

        private Text CreateRouteText(Transform parent, string name, string value)
        {
            var text = CreateManagementText(parent, name, true);
            text.text = value;
            text.fontSize = text.resizeTextMaxSize = 18;
            text.resizeTextMinSize = 10;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            var layout = text.GetComponent<LayoutElement>();
            layout.minWidth = 80; layout.preferredWidth = 180; layout.flexibleWidth = 1;
            return text;
        }

        const float TransitRowHeight = 24f;

        // A navigable report city is in the cached report AND still live: the report's owner
        // is the current player, owns the city now, and the city still stands on its tile.
        private bool IsReportCity(City city)
        {
            if (city == null || this.viewModel == null || this.viewModel.Cities == null) return false;
            bool cached = false;
            for (int i = 0; i < this.viewModel.Cities.Count && !cached; i++)
                cached = this.viewModel.Cities[i].City == city;
            return cached && IsLiveReportCity(city);
        }

        private bool IsLiveReportCity(City city)
        {
            var owner = this.managementPlayer;
            return city != null && owner != null && Game.IsInitialized() &&
                Game.Current.GetCurrentPlayer() == owner && city.Player == owner &&
                city.Tile != null && city.Tile.City == city && owner.GetCities().Contains(city);
        }

        // UI-only close for when no game is loaded: the normal exit and CancelDestination touch
        // Game.Current through the production-mode setters, so they cannot run here.
        private void CloseWithoutGame()
        {
            CloseArmyOverview();
            ClearDestinationOverlay();
            ClearVectorPresentation();
            if (this.selectingDestination)
            {
                this.selectingDestination = false;
                if (this.locButton != null) this.locButton.GetComponentInChildren<Text>().text = "Loc";
            }

            this.armySelectedIndex = -1;
            if (this.unityManager != null) this.unityManager.ProductionMode = ProductionMode.None;
            this.gameObject.SetActive(false);
        }

        /// <summary>
        /// Checks the cached report against live state. Returns true when the report is current
        /// (or not a report). A changed owner or a report with no live city closes the panel; a
        /// changed roster or a lost selected city rebuilds the report. Returns false in both cases.
        /// </summary>
        private bool RevalidateReport()
        {
            if (this.panelMode != ProductionPanelMode.Management || this.viewModel == null ||
                this.viewModel.Cities == null || !this.gameObject.activeSelf)
            {
                return true;
            }

            if (!Game.IsInitialized())
            {
                CloseWithoutGame();
                return false;
            }

            var owner = this.managementPlayer;
            if (owner == null || Game.Current.GetCurrentPlayer() != owner)
            {
                OnExitClick();
                return false;
            }

            var live = owner.GetCities();
            bool stale = live.Count != this.viewModel.Cities.Count || !IsLiveReportCity(this.productionCity);
            for (int i = 0; i < live.Count && !stale; i++)
                stale = !ReferenceEquals(live[i], this.viewModel.Cities[i].City);
            if (!stale) return true;

            var standing = live.Where(city => city.Tile != null && city.Tile.City == city).ToList();
            if (standing.Count == 0)
            {
                OnExitClick();
                return false;
            }

            // A changed destination roster must not cancel a still-valid source selection.
            if (this.selectingDestination && standing.Contains(this.productionCity))
            {
                this.viewModel = ProductionPanelViewModelBuilder.BuildManagement(owner, this.productionCity);
                RefreshDynamicControls();
                this.destinationOverlay?.Refresh();
                return true;
            }

            if (!standing.Contains(this.productionCity))
            {
                this.productionCity = standing.Contains(owner.Capitol) ? owner.Capitol : standing[0];
                this.armySelectedIndex = -1;
            }

            InitializeProduction();
            return false;
        }

        /// <summary>
        /// Minimap city navigation for the production report. Ignored outside management
        /// mode, while a vector destination is being chosen, and for cities not in the report.
        /// Navigation only changes which city the report shows.
        /// </summary>
        public bool NavigateReportTo(City city)
        {
            if (!RevalidateReport() && !this.gameObject.activeSelf) return false;
            if (!this.gameObject.activeInHierarchy || this.panelMode != ProductionPanelMode.Management ||
                this.selectingDestination || IsArmyOverviewOpen || city == null || city == this.productionCity ||
                !IsReportCity(city))
            {
                return false;
            }

            SelectManagementCity(city);
            return true;
        }

        // Arriving units come from other cities' delivery queues; departing units are this
        // city's queued deliveries to another city. Training is not in transit.
        private void RefreshTransit(ProductionCityViewModel selected)
        {
            if (this.transitText == null) return;
            // Deliveries returning home (rerouted after their destination was lost, or waiting
            // at home) count once as arriving; other cities' deliveries here come from routes.
            var arriving = selected.IncomingSources.SelectMany(route => route.Deliveries)
                .Concat(selected.OutgoingDeliveries.Where(delivery =>
                    delivery.DestinationCity == null || delivery.DestinationCity == selected.City))
                .ToArray();
            var departing = selected.OutgoingDeliveries
                .Where(delivery => delivery.DestinationCity != null && delivery.DestinationCity != selected.City).ToArray();
            bool any = arriving.Length > 0 || departing.Length > 0;
            this.transitText.transform.parent.gameObject.SetActive(any);
            this.transitText.text = any
                ? $"In transit: {DescribeTransit(arriving)} arriving / {DescribeTransit(departing)} departing"
                : string.Empty;
        }

        private static string DescribeTransit(ProductionDeliveryViewModel[] deliveries)
        {
            if (deliveries.Length == 0) return "none";
            return string.Join(", ", deliveries
                .GroupBy(delivery => delivery.ArmyDisplayName ?? string.Empty)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => group.Count() == 1 ? group.Key : group.Key + " x" + group.Count()));
        }

        private static string TransitText(ProductionRouteViewModel route, int bucket)
        {
            var groups = route.Deliveries.Where(delivery => bucket == 2 ? delivery.TurnsRemaining >= 2 :
                bucket == 1 ? delivery.TurnsRemaining == 1 : delivery.TurnsRemaining <= 0)
                .GroupBy(delivery => new { delivery.ArmyDisplayName, delivery.TurnsRemaining });
            var lines = groups.Select(group => group.Key.ArmyDisplayName + (group.Count() > 1 ? " x" + group.Count() : "") +
                (group.Key.TurnsRemaining > 2 ? " (" + group.Key.TurnsRemaining + "t)" : "")).ToArray();
            return lines.Length == 0 ? "-" : string.Join("\n", lines);
        }

        private static void SetButtonText(Button button, string value)
        {
            var label = button.GetComponentInChildren<Text>();
            if (label != null)
            {
                label.text = value;
            }
        }

        private string BuildStatusText(ProductionCityViewModel selected)
        {
            return this.panelMode == ProductionPanelMode.Management
                ? $"{this.viewModel.SelectedCityIndex + 1}/{this.viewModel.Cities.Count} owned cities"
                : "Single-city production";
        }

        private void SetStatus(string value)
        {
            if (this.statusText != null)
            {
                this.statusText.text = value;
            }
        }
    }
}
