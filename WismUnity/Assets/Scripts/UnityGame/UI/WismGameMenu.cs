using System;
using System.Collections.Generic;
using System.Linq;
using Assets.Scripts.Managers;
using Wism.Client.Commands.Armies;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace Assets.Scripts.UI
{
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(-100)]
    public sealed class WismGameMenu : MonoBehaviour
    {
        private static readonly Color Stone = new Color32(128, 128, 128, 255);
        private UnityManager manager;
        private GameObject canvasRoot;
        private GameObject initialLoadBackdrop;
        private Text initialLoadNotice;
        private GameObject shield;
        private GameObject menu;
        private GameObject confirmation;
        private Button openButton;

        // Only the non-destructive Menu opener responds on press. Leave submit
        // and programmatic clicks on Button's normal activation path.
        private sealed class MenuPress : MonoBehaviour, IPointerDownHandler
        {
            public WismGameMenu Owner;

            public void OnPointerDown(PointerEventData data)
            {
                if (data.button != PointerEventData.InputButton.Left ||
                    !Owner.openButton.IsActive() || !Owner.openButton.IsInteractable() ||
                    Owner.IsOpen || !Owner.CanOpen)
                {
                    return;
                }

                Owner.Open();
                if (Owner.IsOpen)
                {
                    // This press already opened the menu. Do not toggle it on release.
                    data.eligibleForClick = false;
                }
            }
        }

        private Button reportsButton;
        private Button viewButton;
        private Button capitalButton;
        private Button inventoryButton;
        private Button heroesButton;
        public HeroControlsView HeroControls { get; private set; }
        private GameObject viewMenu;
        private GameObject ordersMenu;
        private Button ordersButton;
        private Button buildButton;
        private Button razeButton;
        private Button disbandButton;
        private GameObject disbandConfirmation;
        private Text disbandTitle;
        private Text disbandDetails;
        private ScrollRect disbandScroll;
        private Button disbandCancel;
        private DisbandArmiesCommand pendingDisband;
        private Toggle observeToggle;
        private Toggle combatToggle;
        private Toggle soundToggle;
        private GameObject aboutPanel;
        private Button controlButton;
        private Action refreshDisplay;
        public PlayerControlView PlayerControls { get; private set; }
        public StrategicReportView Reports { get; private set; }
        private Button saveButton;
        private Button loadButton;
        private Button exitButton;
        private Button cancelButton;
        private InputMode previousMode;
        private GameObject previousSelection;
        private bool exitRequested;
        private Font font;
        private bool canIssueOrders;
        private bool canInspectHeroes;
        private bool canIssueGameplay;
        private readonly Dictionary<GameplayAction, Button> gameplayButtons = new Dictionary<GameplayAction, Button>();
        private readonly Dictionary<GameplayAction, string> gameplayLabels = new Dictionary<GameplayAction, string>();
        private const float SaveReattestTimeoutSeconds = 2f;
        private const string SaveUnavailableMessage = "Save unavailable right now. Finish the current action, then try again.";
        private bool savePending;
        private float saveDeadline;
        private int saveRequestCommandId;

        public bool IsSaveDeferred => savePending;
        public bool IsOpen => shield != null && shield.activeSelf;
        public bool IsConfirmingExit => confirmation != null && confirmation.activeSelf;
        public bool IsConfirmingDisband => disbandConfirmation != null && disbandConfirmation.activeSelf;
        public Action ApplicationExit { get; set; } = ExitApplication;

        public void Initialize(UnityManager owner)
        {
            manager = owner ?? throw new ArgumentNullException(nameof(owner));
            if (canvasRoot != null) return;
            font = UnityUtilities.GameObjectHardFind("CityProductionPanel")
                .GetComponentsInChildren<Text>(true).FirstOrDefault(text => text.font != null)?.font
                ?? WismFontResolver.Resolve();
            canvasRoot = new GameObject("GameMenuCanvas", typeof(RectTransform), typeof(Canvas),
                typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasRoot.transform.SetParent(transform, false);
            var canvas = canvasRoot.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 1000;
            var scaler = canvasRoot.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1024, 768);
            scaler.matchWidthOrHeight = 1;
            openButton = Button(canvasRoot.transform, "OpenGameMenu", "Menu", "game.menu", () => { if (IsOpen) Cancel(); else Open(); });
            openButton.gameObject.AddComponent<MenuPress>().Owner = this;
            Place((RectTransform)openButton.transform, new Vector2(0, 1), new Vector2(8, -8), new Vector2(100, 44));
            reportsButton = Button(canvasRoot.transform, "OpenReports", "Reports", "game.reports", () => OpenReports());
            Place((RectTransform)reportsButton.transform, new Vector2(0, 1), new Vector2(116, -8), new Vector2(128, 44));
            viewButton = Button(canvasRoot.transform, "OpenViewMenu", "View", "game.view", OpenView);
            Place((RectTransform)viewButton.transform, new Vector2(0, 1), new Vector2(252, -8), new Vector2(100, 44));
            ordersButton = Button(canvasRoot.transform, "OpenOrdersMenu", "Orders", "game.orders", OpenOrders);
            Place((RectTransform)ordersButton.transform, new Vector2(0, 1), new Vector2(360, -8), new Vector2(112, 44));
            shield = Panel(canvasRoot.transform, "MenuBackdrop", new Color(0, 0, 0, 0.25f));
            Stretch((RectTransform)shield.transform);
            shield.AddComponent<Button>().onClick.AddListener(Cancel);

            menu = Panel(shield.transform, "GameMenu", Stone);
            bool windows = Application.platform == RuntimePlatform.WindowsPlayer ||
                           Application.platform == RuntimePlatform.WindowsEditor;
            Place((RectTransform)menu.transform, new Vector2(0, 1), new Vector2(8, -56),
                new Vector2(304, windows ? 540 : 396));
            observeToggle = Preference("ObserveMovement", "Observe AI Moves", "game.observe", 8,
                value => manager.ObserveAiMovement = value);
            combatToggle = Preference("ShowAiCombat", "Show AI Combat", "game.show-ai-combat", 56,
                value => manager.ShowAiCombat = value);
            soundToggle = Preference("SoundEnabled", "Sound", "game.sound", 104,
                value => manager.SoundEnabled = value);
            saveButton = Button(menu.transform, "SaveGame", "Save Game", "game.save", () => OpenPersistence(true));
            loadButton = Button(menu.transform, "LoadGame", "Load Game", "game.load", () => OpenPersistence(false));
            exitButton = Button(menu.transform, "ExitGame", "Exit Game...", "game.exit.request", RequestExit);
            PlaceRow(saveButton, 152);
            PlaceRow(loadButton, 200);
            PlaceRow(exitButton, 248);
            var aboutButton = Button(menu.transform, "AboutWism", "About WISM", "game.about", OpenAbout);
            PlaceRow(aboutButton, 296);
            controlButton = Button(menu.transform, "PlayerControl", "Player Control", "game.control", OpenPlayerControls);
            PlaceRow(controlButton, 344);
            if (windows)
            {
                var mode = Button(menu.transform, "DisplayMode", "Display Mode", "game.display.mode");
                var size = Button(menu.transform, "DisplayResolution", "Resolution", "game.display.resolution");
                var apply = Button(menu.transform, "ApplyDisplay", "Apply Display", "game.display.apply");
                PlaceRow(mode, 392);
                PlaceRow(size, 440);
                PlaceRow(apply, 488);
                refreshDisplay = WindowsDisplaySettings.Connect(mode, size, apply);
            }
            viewMenu = Panel(shield.transform, "ViewMenu", Stone);
            Place((RectTransform)viewMenu.transform, new Vector2(0, 1), new Vector2(252, -56), new Vector2(240, 348));
            capitalButton = Button(viewMenu.transform, "Capital", "Capital", "view.capital", NavigateToCapital);
            Place((RectTransform)capitalButton.transform, new Vector2(0, 1), new Vector2(8, -8), new Vector2(224, 44));
            inventoryButton = Button(viewMenu.transform, "Inventory", "Inventory", "heroes.inventory", () => OpenHeroes(false));
            heroesButton = Button(viewMenu.transform, "FindHeroes", "Find Heroes", "heroes.find", () => OpenHeroes(true));
            Place((RectTransform)inventoryButton.transform, new Vector2(0, 1), new Vector2(8, -56), new Vector2(224, 44));
            Place((RectTransform)heroesButton.transform, new Vector2(0, 1), new Vector2(8, -104), new Vector2(224, 44));
            GameplayButton(viewMenu.transform, GameplayAction.TakeItem, "Take Item", 8, 152);
            GameplayButton(viewMenu.transform, GameplayAction.DropItem, "Drop Item", 8, 200);
            GameplayButton(viewMenu.transform, GameplayAction.Search, "Search Location", 8, 248);
            GameplayButton(viewMenu.transform, GameplayAction.Stack, "Stack", 8, 296);
            viewMenu.SetActive(false);
            ordersMenu = Panel(shield.transform, "OrdersMenu", Stone);
            Place((RectTransform)ordersMenu.transform, new Vector2(0, 1), new Vector2(360, -56), new Vector2(480, 300));
            buildButton = Button(ordersMenu.transform, "Build", "Build", "orders.build", () => Order(true));
            razeButton = Button(ordersMenu.transform, "Raze", "Raze", "orders.raze", () => Order(false));
            disbandButton = Button(ordersMenu.transform, "Disband", "Disband...", "orders.disband", RequestDisband);
            Place((RectTransform)buildButton.transform, new Vector2(0, 1), new Vector2(8, -8), new Vector2(224, 44));
            Place((RectTransform)razeButton.transform, new Vector2(0, 1), new Vector2(8, -56), new Vector2(224, 44));
            Place((RectTransform)disbandButton.transform, new Vector2(0, 1), new Vector2(8, -104), new Vector2(224, 44));
            GameplayButton(ordersMenu.transform, GameplayAction.NextArmy, "Next Army", 8, 152);
            GameplayButton(ordersMenu.transform, GameplayAction.SkipArmy, "Skip Army", 8, 200);
            GameplayButton(ordersMenu.transform, GameplayAction.Defend, "Defend", 8, 248);
            GameplayButton(ordersMenu.transform, GameplayAction.Production, "Production", 248, 8);
            GameplayButton(ordersMenu.transform, GameplayAction.ManageProduction, "Owned Cities", 248, 56);
            GameplayButton(ordersMenu.transform, GameplayAction.EndTurn, "End Turn", 248, 104);
            ordersMenu.SetActive(false);

            confirmation = Panel(shield.transform, "ExitConfirmation", Stone);
            var rect = (RectTransform)confirmation.transform;
            rect.anchorMin = new Vector2(0.5f, 0.5f);
            rect.anchorMax = rect.anchorMin;
            rect.pivot = rect.anchorMin;
            rect.sizeDelta = new Vector2(440, 200);
            var title = WismUiFactory.CreateText(rect, "Title", "Exit WISM?", 24, TextAnchor.MiddleCenter);
            title.color = Color.black;
            title.font = font;
            Place(title.rectTransform, new Vector2(0, 1), new Vector2(16, -12), new Vector2(408, 44));
            var message = WismUiFactory.CreateText(rect, "Message", "Unsaved progress will be lost.", 18, TextAnchor.MiddleCenter);
            message.color = Color.black;
            message.font = font;
            Place(message.rectTransform, new Vector2(0, 1), new Vector2(16, -60), new Vector2(408, 52));
            cancelButton = Button(rect, "CancelExit", "Cancel", "game.exit.cancel", Cancel);
            var confirm = Button(rect, "ConfirmExit", "Exit Game", "game.exit.confirm", ConfirmExit);
            Place((RectTransform)cancelButton.transform, new Vector2(0, 1), new Vector2(16, -136), new Vector2(196, 44));
            Place((RectTransform)confirm.transform, new Vector2(0, 1), new Vector2(228, -136), new Vector2(196, 44));
            var reportRoot = new GameObject("StrategicReports", typeof(RectTransform), typeof(StrategicReportView));
            reportRoot.transform.SetParent(shield.transform, false);
            Stretch((RectTransform)reportRoot.transform);
            Reports = reportRoot.GetComponent<StrategicReportView>();
            Reports.Initialize(manager, font, Close);
            reportRoot.SetActive(false);
            var heroRoot = new GameObject("HeroControls", typeof(RectTransform), typeof(HeroControlsView));
            heroRoot.transform.SetParent(shield.transform, false);
            HeroControls = heroRoot.GetComponent<HeroControlsView>();
            HeroControls.Initialize(manager, font, Close);
            InitializeAbout();
            var controlRoot = new GameObject("PlayerControls", typeof(RectTransform), typeof(PlayerControlView));
            controlRoot.transform.SetParent(shield.transform, false);
            PlayerControls = controlRoot.GetComponent<PlayerControlView>();
            PlayerControls.Initialize(manager, font, Close);
            InitializeDisband();
            WismUiSurface.Ensure(canvasRoot, "game-menu", WismUiControlState.Normal, WismUiControlState.Disabled);
            shield.SetActive(false);
            confirmation.SetActive(false);
            SetNavigation(false);
            if (owner.AwaitingInitialLoad && owner.InteractiveUI && owner.SaveLoadPicker != null)
                ShowInitialLoadBackdrop(owner.SaveLoadPicker.transform);
        }

        private void ShowInitialLoadBackdrop(Transform picker)
        {
            // The provisional world, minimap and treasury are on a different canvas.
            // Stay behind the real picker, including while it is cleared for a retry.
            initialLoadBackdrop = Panel(picker.parent, "InitialLoadBackdrop", new Color32(34, 35, 37, 255));
            var rect = (RectTransform)initialLoadBackdrop.transform;
            Stretch(rect);
            rect.SetSiblingIndex(picker.GetSiblingIndex());
            var label = new GameObject("InitialLoadNotice", typeof(RectTransform), typeof(Text));
            label.transform.SetParent(rect, false);
            initialLoadNotice = label.GetComponent<Text>();
            initialLoadNotice.font = font;
            initialLoadNotice.fontSize = 22;
            initialLoadNotice.alignment = TextAnchor.MiddleCenter;
            initialLoadNotice.supportRichText = false;
            initialLoadNotice.raycastTarget = false;
            initialLoadNotice.text = "Loading the game...";
            var area = initialLoadNotice.rectTransform;
            area.anchorMin = new Vector2(.05f, .02f);
            area.anchorMax = new Vector2(.95f, .2f);
            area.offsetMin = area.offsetMax = Vector2.zero;
            canvasRoot.SetActive(false);
        }

        internal void ShowInitialLoadNotice(string message)
        {
            if (initialLoadNotice != null) initialLoadNotice.text = message;
        }

        private bool CanOpen => manager != null && manager.ExecutionMode == ExecutionMode.Running &&
            (manager.InputManager.InputMode == InputMode.Game || manager.InputManager.InputMode == InputMode.AITurn);

        private bool CanPersist => manager != null && !manager.InputManager.EndTurnPending &&
            (Wism.Client.Core.Game.Current.GameState == Wism.Client.Core.GameState.GameOver ||
             manager.InputManager.CanAcceptGameplayInput) &&
            manager.LastCommandId == (manager.GameManager.ControllerProvider.CommandController.GetLastCommand()?.Id ?? 0);

        private bool CanInspectState => Wism.Client.Core.Game.Current.GameState == Wism.Client.Core.GameState.Ready ||
            Wism.Client.Core.Game.Current.GameState == Wism.Client.Core.GameState.SelectedArmy ||
            Wism.Client.Core.Game.Current.GameState == Wism.Client.Core.GameState.GameOver;

        private void Update()
        {
            if (openButton == null || initialLoadBackdrop != null) return;
            if (savePending) ServicePendingSave();
            openButton.interactable = IsOpen || CanOpen;
            reportsButton.interactable = IsOpen || CanOpen;
            viewButton.interactable = IsOpen || CanOpen;
            ordersButton.interactable = IsOpen || CanOpen;
            if (!IsOpen && CanOpen && WismUiInputAdapter.MenuPressedThisFrame()) Open();
            if (!IsOpen && CanOpen && WismUiInputAdapter.ApplicationExitPressedThisFrame()) RequestExit();
            if (!IsOpen && CanOpen && manager.InteractiveUI)
            {
                if (WismUiInputAdapter.InventoryPressedThisFrame()) OpenHeroes(false);
                else if (WismUiInputAdapter.FindHeroesPressedThisFrame()) OpenHeroes(true);
            }
            if (!IsOpen) return;
            bool escape = Input.GetKeyDown(KeyCode.Escape);
#if ENABLE_INPUT_SYSTEM
            escape |= Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame;
#endif
            if (escape) Cancel();
        }

        public void Open()
        {
            if (IsOpen || !CanOpen) return;
            if (savePending) CancelPendingSave();
            previousMode = manager.InputManager.InputMode;
            previousSelection = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
            saveButton.interactable = loadButton.interactable = CanPersist;
            canIssueOrders = CanPersist && manager.InputManager.CanAcceptGameplayInput &&
                Wism.Client.Core.Game.Current.ArmiesSelected();
            canIssueGameplay = CanPersist && previousMode == InputMode.Game;
            RefreshGameplayButtons();
            canInspectHeroes = CanPersist && CanInspectState && manager.InteractiveUI &&
                Wism.Client.Core.Game.Current.GetCurrentPlayer()?.IsHuman == true;
            observeToggle.SetIsOnWithoutNotify(manager.ObserveAiMovement);
            combatToggle.SetIsOnWithoutNotify(manager.ShowAiCombat);
            soundToggle.SetIsOnWithoutNotify(manager.SoundEnabled);
            refreshDisplay?.Invoke();
            aboutPanel.SetActive(false);
            PlayerControls.gameObject.SetActive(false);
            controlButton.interactable = Wism.Client.Core.Game.Current.GameState != Wism.Client.Core.GameState.GameOver;
            capitalButton.interactable = manager.CanNavigateToCapital;
            capitalButton.GetComponentInChildren<Text>().text = capitalButton.interactable ? "Capital" : "No owned capital";
            inventoryButton.interactable = heroesButton.interactable = canInspectHeroes;
            exitRequested = false;
            menu.SetActive(true);
            viewMenu.SetActive(false);
            ordersMenu.SetActive(false);
            Reports.gameObject.SetActive(false);
            HeroControls.gameObject.SetActive(false);
            confirmation.SetActive(false);
            shield.SetActive(true);
            SetNavigation(true);
            manager.InputManager.SetInputMode(InputMode.UI);
            Select(exitButton.gameObject);
        }

        public void RequestExit()
        {
            aboutPanel?.SetActive(false);
            PlayerControls?.gameObject.SetActive(false);
            if (IsConfirmingDisband) return;
            if (!IsOpen) Open();
            if (!IsOpen || exitRequested) return;
            menu.SetActive(false);
            viewMenu.SetActive(false);
            ordersMenu.SetActive(false);
            Reports.gameObject.SetActive(false);
            confirmation.SetActive(true);
            HeroControls.gameObject.SetActive(false);
            Select(cancelButton.gameObject);
        }

        public void ConfirmExit()
        {
            if (!IsConfirmingExit || exitRequested) return;
            exitRequested = true;
            ApplicationExit();
        }

        public void Cancel()
        {
            if (!IsOpen || exitRequested) return;
            if (IsConfirmingDisband) { Close(); return; }
            if (IsConfirmingExit)
            {
                confirmation.SetActive(false);
                menu.SetActive(true);
                Select(exitButton.gameObject);
                return;
            }
            Close();
        }

        public void Close()
        {
            if (!IsOpen || exitRequested) return;
            shield.SetActive(false);
            aboutPanel.SetActive(false);
            PlayerControls.gameObject.SetActive(false);
            viewMenu.SetActive(false);
            ordersMenu.SetActive(false);
            Reports.gameObject.SetActive(false);
            confirmation.SetActive(false);
            disbandConfirmation.SetActive(false);
            pendingDisband = null;
            SetNavigation(false);
            manager.InputManager.SetInputMode(previousMode);
            HeroControls.gameObject.SetActive(false);
            manager.InputManager.SkipInput();
            Select(previousSelection != null && previousSelection.activeInHierarchy ? previousSelection : null);
        }

        public void ResetForGame()
        {
            if (initialLoadBackdrop != null)
            {
                initialLoadBackdrop.SetActive(false);
                Destroy(initialLoadBackdrop);
                initialLoadBackdrop = null;
                initialLoadNotice = null;
                canvasRoot.SetActive(true);
            }
            if (PlayerControls != null) PlayerControls.gameObject.SetActive(false);
            savePending = false;
            exitRequested = false;
            if (shield != null) shield.SetActive(false);
            if (confirmation != null) confirmation.SetActive(false);
            if (Reports != null) Reports.gameObject.SetActive(false);
            if (viewMenu != null) viewMenu.SetActive(false);
            if (ordersMenu != null) ordersMenu.SetActive(false);
            if (HeroControls != null) HeroControls.gameObject.SetActive(false);
            if (disbandConfirmation != null) disbandConfirmation.SetActive(false);
            pendingDisband = null;
            SetNavigation(false);
        }

        public void OpenReports(StrategicReportKind kind = StrategicReportKind.Cities)
        {
            if (!IsOpen) Open();
            if (!IsOpen || IsConfirmingExit || IsConfirmingDisband || exitRequested) return;
            aboutPanel.SetActive(false);
            PlayerControls.gameObject.SetActive(false);
            menu.SetActive(false);
            viewMenu.SetActive(false);
            ordersMenu.SetActive(false);
            HeroControls.gameObject.SetActive(false);
            Reports.Open(kind);
            Select(Reports.GetComponentsInChildren<Button>().First(button => button.name == "Report" + kind).gameObject);
        }

        private void OpenPersistence(bool saving)
        {
            if (!IsOpen || IsConfirmingExit || IsConfirmingDisband || !CanPersist) return;
            Close();
            if (saving) RequestSave();
            else manager.HandleSaveLoadPicker(false);
        }

        /// <summary>
        /// Shared Save entry for the menu and the keyboard shortcut. A just-applied transition
        /// (e.g. Player Control) revokes the permit, and an open picker blocks reattestation, so
        /// at committed idle this waits for the real fixed-tick checkpoint before opening the picker.
        /// Otherwise it opens the picker exactly as before; the picker's Save still requires the permit.
        /// </summary>
        public void RequestSave()
        {
            if (savePending) return;
            if (!manager.HasCurrentSavePermit() && manager.IsAtCommittedHumanIdle(out _))
            {
                savePending = true;
                saveDeadline = Time.unscaledTime + SaveReattestTimeoutSeconds;
                saveRequestCommandId = LastQueuedCommandId;
                manager.InputManager.SkipInput();
                manager.NotifyUser("Preparing to save...");
                return;
            }
            manager.HandleSaveLoadPicker(true);
        }

        private int LastQueuedCommandId =>
            manager.GameManager.ControllerProvider.CommandController.GetLastCommand()?.Id ?? 0;

        private void ServicePendingSave()
        {
            var input = manager.InputManager;
            // Cancellation is decided before the permit: a permit regained after intervening work or
            // after expiry must not bypass the request's declared cancellation.
            if (IsOpen || input.InputMode != InputMode.Game || manager.IsExecutionHalted || !CanPersist ||
                Time.unscaledTime > saveDeadline || LastQueuedCommandId != saveRequestCommandId ||
                !manager.IsAtCommittedHumanIdle(out _))
            {
                CancelPendingSave();
                return;
            }
            if (manager.HasCurrentSavePermit())
            {
                savePending = false;
                manager.HandleSaveLoadPicker(true);
                return;
            }
            input.SkipInput();
        }

        private void CancelPendingSave()
        {
            savePending = false;
            manager.NotifyUser(SaveUnavailableMessage);
        }

        public void OpenView()
        {
            if (!IsOpen) Open();
            if (!IsOpen || IsConfirmingExit || IsConfirmingDisband || exitRequested) return;
            aboutPanel.SetActive(false);
            PlayerControls.gameObject.SetActive(false);
            menu.SetActive(false);
            Reports.gameObject.SetActive(false);
            viewMenu.SetActive(true);
            ordersMenu.SetActive(false);
            HeroControls.gameObject.SetActive(false);
            Select(capitalButton.interactable ? capitalButton.gameObject : null);
        }

        public void OpenOrders()
        {
            if (!IsOpen) Open();
            if (!IsOpen || IsConfirmingExit || IsConfirmingDisband || exitRequested) return;
            aboutPanel.SetActive(false);
            PlayerControls.gameObject.SetActive(false);
            menu.SetActive(false);
            viewMenu.SetActive(false);
            Reports.gameObject.SetActive(false);
            ordersMenu.SetActive(true);
            HeroControls.gameObject.SetActive(false);
            bool canOrder = canIssueOrders && Wism.Client.Core.Game.Current.GameState != Wism.Client.Core.GameState.GameOver &&
                previousMode == InputMode.Game && Wism.Client.Core.Game.Current.ArmiesSelected();
            buildButton.interactable = razeButton.interactable = canOrder;
            buildButton.GetComponentInChildren<Text>().text = canOrder ? "Build" : "Build (unavailable)";
            razeButton.GetComponentInChildren<Text>().text = canOrder ? "Raze" : "Raze (unavailable)";
            var preview = canOrder ? SelectedDisband()?.Preview() : null;
            disbandButton.interactable = manager.InteractiveUI && preview?.CanExecute == true;
            disbandButton.GetComponentInChildren<Text>().text = preview?.RejectionReason == DisbandRejectionReason.HeroesOnly
                ? "Heroes protected" : "Disband...";
            Select(canOrder ? buildButton.gameObject : null);
        }

        private void Order(bool build)
        {
            if (!ordersMenu.activeSelf || !buildButton.interactable) return;
            Close();
            if (build) manager.GameManager.Build();
            else manager.GameManager.RazeCity();
        }

        private void GameplayButton(Transform parent, GameplayAction action, string label, int x, int y)
        {
            var button = Button(parent, "Action" + action, label, "orders." + action.ToString().ToLowerInvariant(),
                () => ExecuteGameplayAction(action));
            Place((RectTransform)button.transform, new Vector2(0, 1), new Vector2(x, -y), new Vector2(224, 44));
            gameplayButtons.Add(action, button);
            gameplayLabels.Add(action, label);
        }

        private void RefreshGameplayButtons()
        {
            foreach (var entry in gameplayButtons)
            {
                var reason = !canIssueGameplay ? "Orders unavailable" : manager.InputManager.GameplayActionUnavailableReason(entry.Key);
                entry.Value.interactable = reason == null;
                var label = entry.Value.GetComponentInChildren<Text>();
                label.fontSize = reason == null ? 20 : 14;
                label.text = gameplayLabels[entry.Key] + (reason == null ? "" : "\n" + reason);
            }
        }

        private void ExecuteGameplayAction(GameplayAction action)
        {
            if (!IsOpen || IsConfirmingExit || IsConfirmingDisband || exitRequested || !canIssueGameplay ||
                !gameplayButtons[action].gameObject.activeInHierarchy ||
                manager.InputManager.GameplayActionUnavailableReason(action) != null) return;
            Close();
            // The shared dispatcher rechecks turn, queue and selection after returning input.
            manager.InputManager.TryExecuteGameplayAction(action);
        }

        public void OpenHeroes(bool find)
        {
            // Check before Open changes the input mode; a rejected shortcut opens no modal.
            if (!IsOpen && (!CanOpen || !CanPersist || !CanInspectState || !manager.InteractiveUI ||
                Wism.Client.Core.Game.Current.GetCurrentPlayer()?.IsHuman != true)) return;
            if (!IsOpen) Open();
            if (!IsOpen || !canInspectHeroes || !CanInspectState || IsConfirmingExit || IsConfirmingDisband || exitRequested ||
                manager.InputManager.EndTurnPending || Wism.Client.Core.Game.Current.GetCurrentPlayer()?.IsHuman != true) return;
            aboutPanel.SetActive(false);
            PlayerControls.gameObject.SetActive(false);
            menu.SetActive(false);
            viewMenu.SetActive(false);
            ordersMenu.SetActive(false);
            Reports.gameObject.SetActive(false);
            HeroControls.Open(find);
        }

        private void NavigateToCapital()
        {
            if (!viewMenu.activeSelf || !manager.CanNavigateToCapital) return;
            Close();
            manager.GoToCapitol(Wism.Client.Core.Game.Current.GetCurrentPlayer());
        }

        private void InitializeAbout()
        {
            aboutPanel = Panel(shield.transform, "AboutPanel", Stone);
            var rect = (RectTransform)aboutPanel.transform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(.5f, .5f);
            rect.sizeDelta = new Vector2(440, 240);
            var title = WismUiFactory.CreateText(rect, "AboutTitle", "WISM", 26, TextAnchor.MiddleCenter);
            title.font = font;
            title.color = Color.black;
            Place(title.rectTransform, new Vector2(0, 1), new Vector2(16, -12), new Vector2(408, 40));
            var details = WismUiFactory.CreateText(rect, "AboutDetails",
                "Version " + Application.version + "\nTurn-based fantasy strategy.\nAn independent project, not an official Warlords release.",
                18, TextAnchor.MiddleCenter);
            details.font = font;
            details.color = Color.black;
            Place(details.rectTransform, new Vector2(0, 1), new Vector2(16, -58), new Vector2(408, 110));
            var close = Button(rect, "CloseAbout", "Close", "game.about.close", Close);
            Place((RectTransform)close.transform, new Vector2(0, 1), new Vector2(122, -180), new Vector2(196, 44));
            aboutPanel.SetActive(false);
        }

        public void OpenAbout()
        {
            if (!IsOpen) Open();
            if (!IsOpen || IsConfirmingExit || IsConfirmingDisband || exitRequested) return;
            PlayerControls.gameObject.SetActive(false);
            menu.SetActive(false);
            viewMenu.SetActive(false);
            ordersMenu.SetActive(false);
            Reports.gameObject.SetActive(false);
            HeroControls.gameObject.SetActive(false);
            aboutPanel.SetActive(true);
            Select(aboutPanel.GetComponentInChildren<Button>().gameObject);
        }

        public void OpenPlayerControls()
        {
            if (!IsOpen) Open();
            if (!IsOpen || IsConfirmingExit || IsConfirmingDisband || exitRequested ||
                Wism.Client.Core.Game.Current.GameState == Wism.Client.Core.GameState.GameOver) return;
            aboutPanel.SetActive(false);
            menu.SetActive(false);
            viewMenu.SetActive(false);
            ordersMenu.SetActive(false);
            Reports.gameObject.SetActive(false);
            HeroControls.gameObject.SetActive(false);
            PlayerControls.Open();
        }

        private void SetNavigation(bool visible)
        {
            foreach (var button in new[] { reportsButton, viewButton, ordersButton })
            {
                if (button == null) continue;
                button.gameObject.SetActive(visible);
                if (visible) button.transform.SetAsLastSibling();
            }
            if (openButton != null) openButton.transform.SetAsLastSibling();
        }

        private DisbandArmiesCommand SelectedDisband()
        {
            var armies = Wism.Client.Core.Game.Current.GetSelectedArmies();
            return armies == null ? null : new DisbandArmiesCommand(manager.GameManager.ControllerProvider.ArmyController, armies);
        }

        public void RequestDisband()
        {
            if (IsConfirmingExit || IsConfirmingDisband || !manager.InteractiveUI) return;
            if (!IsOpen && (!CanOpen || !CanPersist || !manager.InputManager.CanAcceptGameplayInput)) return;
            var candidate = SelectedDisband();
            var preview = candidate?.Preview();
            if (preview?.CanExecute != true) return;
            if (!IsOpen) Open();
            if (!IsOpen || !canIssueOrders || previousMode != InputMode.Game) return;
            aboutPanel.SetActive(false);
            pendingDisband = candidate;
            PlayerControls.gameObject.SetActive(false);
            menu.SetActive(false);
            ordersMenu.SetActive(false);
            viewMenu.SetActive(false);
            Reports.gameObject.SetActive(false);
            HeroControls.gameObject.SetActive(false);
            int count = preview.ArmiesToDisband.Count;
            disbandTitle.text = $"Disband {count} {(count == 1 ? "army" : "armies")}?";
            disbandDetails.text = "Remove permanently:\n" + string.Join("\n", preview.ArmiesToDisband.Select((army, index) => $"{index + 1}. {army.DisplayName}")) +
                "\n\nKeep heroes and artifacts:\n" + (preview.HeroesToPreserve.Count == 0 ? "None selected" :
                    string.Join("\n", preview.HeroesToPreserve.Select(hero => hero.DisplayName)));
            disbandConfirmation.SetActive(true);
            Canvas.ForceUpdateCanvases();
            disbandDetails.rectTransform.sizeDelta = new Vector2(-24, Mathf.Max(disbandScroll.viewport.rect.height, disbandDetails.preferredHeight + 20));
            disbandScroll.verticalNormalizedPosition = 1;
            Select(disbandCancel.gameObject);
        }

        public void ConfirmDisband()
        {
            if (!IsConfirmingDisband || pendingDisband == null) return;
            var command = pendingDisband;
            var selected = Wism.Client.Core.Game.Current.GetSelectedArmies();
            var valid = !manager.InputManager.EndTurnPending && previousMode == InputMode.Game &&
                Wism.Client.Core.Game.Current.GetCurrentPlayer()?.IsHuman == true &&
                manager.LastCommandId == (manager.GameManager.ControllerProvider.CommandController.GetLastCommand()?.Id ?? 0) &&
                selected != null && selected.SequenceEqual(command.Armies) && command.Preview().CanExecute;
            Close();
            if (valid) manager.GameManager.ControllerProvider.CommandController.AddCommand(command);
        }

        private void InitializeDisband()
        {
            disbandConfirmation = Panel(shield.transform, "DisbandConfirmation", Stone);
            var rect = (RectTransform)disbandConfirmation.transform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(.5f, .5f);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = new Vector2(700, 420);
            disbandTitle = WismUiFactory.CreateText(rect, "DisbandTitle", "Disband armies?", 26, TextAnchor.MiddleLeft);
            disbandTitle.font = font;
            disbandTitle.color = Color.black;
            disbandTitle.rectTransform.anchorMin = new Vector2(0, 1);
            disbandTitle.rectTransform.anchorMax = Vector2.one;
            disbandTitle.rectTransform.offsetMin = new Vector2(20, -64);
            disbandTitle.rectTransform.offsetMax = new Vector2(-20, -12);
            var scrollRoot = Panel(rect, "DisbandList", Color.white);
            var scrollRect = (RectTransform)scrollRoot.transform;
            Stretch(scrollRect);
            scrollRect.offsetMin = new Vector2(20, 84);
            scrollRect.offsetMax = new Vector2(-20, -76);
            scrollRoot.AddComponent<RectMask2D>();
            disbandScroll = scrollRoot.AddComponent<ScrollRect>();
            disbandScroll.viewport = scrollRect;
            disbandScroll.horizontal = false;
            disbandScroll.movementType = ScrollRect.MovementType.Clamped;
            disbandDetails = WismUiFactory.CreateText(scrollRect, "DisbandDetails", "", 22, TextAnchor.UpperLeft);
            disbandDetails.font = font;
            disbandDetails.color = Color.black;
            disbandDetails.supportRichText = false;
            disbandDetails.horizontalOverflow = HorizontalWrapMode.Wrap;
            disbandDetails.verticalOverflow = VerticalWrapMode.Overflow;
            disbandDetails.rectTransform.anchorMin = new Vector2(0, 1);
            disbandDetails.rectTransform.anchorMax = Vector2.one;
            disbandDetails.rectTransform.pivot = new Vector2(.5f, 1);
            disbandDetails.rectTransform.anchoredPosition = new Vector2(0, -10);
            disbandDetails.rectTransform.sizeDelta = new Vector2(-24, 0);
            disbandScroll.content = disbandDetails.rectTransform;
            disbandCancel = Button(rect, "CancelDisband", "Cancel", "orders.disband.cancel", Close);
            var confirm = Button(rect, "ConfirmDisband", "Disband", "orders.disband.confirm", ConfirmDisband);
            Place((RectTransform)disbandCancel.transform, Vector2.zero, new Vector2(20, 20), new Vector2(196, 44));
            Place((RectTransform)confirm.transform, Vector2.right, new Vector2(-20, 20), new Vector2(196, 44));
            disbandConfirmation.SetActive(false);
        }

        private Toggle Preference(string name, string label, string id, float y, UnityEngine.Events.UnityAction<bool> change)
        {
            var root = Panel(menu.transform, name, new Color32(151, 151, 151, 255));
            Place((RectTransform)root.transform, new Vector2(0, 1), new Vector2(8, -y), new Vector2(288, 44));
            var toggle = root.AddComponent<Toggle>();
            toggle.targetGraphic = root.GetComponent<Image>();
            var box = Panel(root.transform, "Checkbox", Color.white);
            Place((RectTransform)box.transform, new Vector2(0, 1), new Vector2(10, -10), new Vector2(24, 24));
            box.GetComponent<Image>().raycastTarget = false;
            var check = WismUiFactory.CreateText(box.transform, "Check", "X", 20, TextAnchor.MiddleCenter);
            check.font = font;
            check.color = Color.black;
            Stretch(check.rectTransform);
            toggle.graphic = check;
            var text = WismUiFactory.CreateText(root.transform, "Label", label, 22, TextAnchor.MiddleLeft);
            text.font = font;
            text.color = Color.black;
            Place(text.rectTransform, new Vector2(0, 1), new Vector2(44, 0), new Vector2(236, 44));
            WismUiControl.Ensure(root, id, WismUiControlRole.Toggle, id, 100);
            toggle.onValueChanged.AddListener(change);
            return toggle;
        }

        private void OnDestroy()
        {
            if (initialLoadBackdrop != null) Destroy(initialLoadBackdrop);
            if (canvasRoot != null) Destroy(canvasRoot);
        }

        private static void ExitApplication()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }

        private static void Select(GameObject target)
        {
            if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(target);
        }

        private Button Button(Transform parent, string name, string label, string action, UnityEngine.Events.UnityAction click = null)
        {
            var button = WismUiFactory.CreateButton(parent, name, label, action, action, overlapPriority: 100);
            button.image.color = new Color32(151, 151, 151, 255);
            var colors = button.colors;
            colors.normalColor = Color.white;
            colors.highlightedColor = new Color32(230, 215, 160, 255);
            colors.selectedColor = colors.highlightedColor;
            colors.pressedColor = new Color32(190, 178, 136, 255);
            button.colors = colors;
            var text = button.GetComponentInChildren<Text>();
            text.color = Color.black;
            text.font = font;
            text.fontSize = 22;
            Bevel((RectTransform)button.transform);
            if (click != null) button.onClick.AddListener(click);
            return button;
        }

        private static GameObject Panel(Transform parent, string name, Color color)
        {
            var panel = new GameObject(name, typeof(RectTransform), typeof(Image));
            panel.transform.SetParent(parent, false);
            panel.GetComponent<Image>().color = color;
            if (name != "MenuBackdrop") Bevel((RectTransform)panel.transform);
            return panel;
        }

        private static void Bevel(RectTransform parent)
        {
            for (int i = 0; i < 4; i++)
            {
                var edge = new GameObject("Border" + i, typeof(RectTransform), typeof(Image));
                edge.transform.SetParent(parent, false);
                var graphic = edge.GetComponent<Image>();
                graphic.color = i < 2 ? new Color32(190, 190, 190, 255) : new Color32(56, 56, 56, 255);
                graphic.raycastTarget = false;
                var rect = (RectTransform)edge.transform;
                Stretch(rect);
                if (i == 0) { rect.anchorMin = Vector2.up; rect.offsetMin = new Vector2(0, -2); }
                else if (i == 1) { rect.anchorMax = Vector2.up; rect.offsetMax = new Vector2(2, 0); }
                else if (i == 2) { rect.anchorMax = Vector2.right; rect.offsetMax = new Vector2(0, 2); }
                else { rect.anchorMin = Vector2.right; rect.offsetMin = new Vector2(-2, 0); }
            }
        }

        private static void PlaceRow(Button button, float y) =>
            Place((RectTransform)button.transform, new Vector2(0, 1), new Vector2(8, -y), new Vector2(288, 44));

        private static void Place(RectTransform rect, Vector2 anchor, Vector2 position, Vector2 size)
        {
            rect.anchorMin = rect.anchorMax = anchor;
            rect.pivot = anchor;
            rect.anchoredPosition = position;
            rect.sizeDelta = size;
        }

        private static void Stretch(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
        }
    }
}
