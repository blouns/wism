using Assets.Scripts.UI;
using Assets.Scripts.Persistance.Entities;
using System.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.IO;
using System.Timers;
using UnityEngine;
using UnityEngine.EventSystems;
using Wism.Client.Core;
using Wism.Client.MapObjects;

namespace Assets.Scripts.Managers
{
    public enum InputMode
    {
        Game,
        ItemDropPicker,
        ItemTakePicker,
        LocationPicker,
        LoadGamePicker,
        SaveGamePicker,
        UI,
        WaitForKey,
        AITurn
    }

    public enum GameKeyboardAction
    {
        None,
        OpenProductionManagement,
        LoadGame
    }

    public enum GameplayAction
    {
        NextArmy, SkipArmy, Defend, Search, TakeItem, DropItem,
        Production, ManageProduction, EndTurn, Stack
    }

    public static class GameKeyboardShortcuts
    {
        public static GameKeyboardAction ResolveLKey(bool shiftHeld)
        {
            return shiftHeld
                ? GameKeyboardAction.LoadGame
                : GameKeyboardAction.OpenProductionManagement;
        }
    }

    public class InputManager : MonoBehaviour
    {
        private UnityManager unityManager;
        private Task<UnityGameEntity> openingSlot;
        private GameManager gameManager;
        private InputHandler inputHandler;

        private Tile lastPressTile;
        private Vector2 lastPressPosition;
        private float lastPressTime = float.NegativeInfinity;
        private bool lastPressWasSelection;
        private Tile pendingSelectAllTile;
        private readonly List<RaycastResult> pointerHits = new List<RaycastResult>();

        public string LastPrimaryAction { get; private set; }
        public int LastPrimaryActionFrame { get; private set; } = -1;
        public int LastPrimaryDeviceId { get; private set; } = -1;
        private readonly Timer mouseRightClickHoldTimer = new Timer();
        private bool holdingRightButton;
        private InputMode inputMode = InputMode.Game;
        private bool skipInput;
        public bool EndTurnPending { get; private set; }

        // No player order may precede the turn-start checkpoint, including startup production
        // (UnityManager defers the turn-1 panel). Startup dialogs use UI input, not this gate.
        public bool CanAcceptGameplayInput => CanAcceptTurnInput &&
            (this.UnityManager == null || !this.UnityManager.AwaitingTurnCheckpoint);

        private bool CanAcceptTurnInput => !EndTurnPending && Game.IsInitialized() &&
            (this.UnityManager == null || !this.UnityManager.IsExecutionHalted) &&
            !this.GameManager.HasPendingLoad &&
            Game.Current.GetCurrentPlayer().IsHuman &&
            Game.Current.GameState != GameState.EndingTurn &&
            Game.Current.GameState != GameState.StartingTurn &&
            Game.Current.GameState != GameState.GameOver;

        public bool TryBeginEndTurn()
        {
            if (EndTurnPending) return false;
            EndTurnPending = true;
            ResetPrimaryGesture();
            SetInputMode(InputMode.AITurn);
            return true;
        }

        public void CompleteEndTurn() => EndTurnPending = false;

        public string GameplayActionUnavailableReason(GameplayAction action)
        {
            if (!Enum.IsDefined(typeof(GameplayAction), action)) return "Unknown action";
            if (!CanAcceptGameplayInput || UnityManager.ExecutionMode != ExecutionMode.Running)
                return "Human turn required";
            // Existing keyboard actions may append to the controller queue. Menu opening
            // separately requires a stable snapshot; do not drop one-frame key presses.
            // The game menu can open while Loc waits for a city. These orders would leave that choice open
            // behind the next player, a newly selected army or a second city picker. Owned Cities ends it itself.
            if (UnityManager.ProductionMode == ProductionMode.SelectDestination &&
                (action == GameplayAction.EndTurn || action == GameplayAction.NextArmy || action == GameplayAction.Production))
                return "Finish or cancel Loc first";
            if (action == GameplayAction.EndTurn) return null;
            if (action == GameplayAction.Production || action == GameplayAction.ManageProduction)
                return Game.Current.GetCurrentPlayer().GetCities().Count == 0 ? "No owned cities" : null;
            if (action == GameplayAction.NextArmy)
                return Game.Current.GetCurrentPlayer().GetArmies().Count == 0 ? "No armies" : null;
            if (!Game.Current.ArmiesSelected()) return "Select an army";
            var armies = Game.Current.GetSelectedArmies();
            if (action == GameplayAction.Search)
                return RuinsSearchEligibility.UnavailableReason(armies, armies[0].Tile.Location);
            if (action == GameplayAction.TakeItem || action == GameplayAction.DropItem)
            {
                var hero = armies.Find(army => army is Hero) as Hero;
                if (hero == null) return "Select a hero";
                var items = action == GameplayAction.TakeItem ? hero.Tile.Items : hero.Items;
                return items == null || items.Count == 0 ? "No items available" : null;
            }
            return null;
        }

        public bool TryExecuteGameplayAction(GameplayAction action)
        {
            if (InputMode != InputMode.Game) return false;
            var reason = GameplayActionUnavailableReason(action);
            if (reason != null)
            {
                if (CanAcceptGameplayInput) UnityManager.NotifyUser(reason);
                return false;
            }
            switch (action)
            {
                case GameplayAction.NextArmy:
                    // Choosing an army leaves the non-modal city picker; otherwise
                    // the army is selected but subsequent map presses cannot move it.
                    if (UnityManager.ProductionMode == ProductionMode.SelectCity)
                    {
                        UnityManager.ProductionMode = ProductionMode.None;
                        ResetPrimaryGesture();
                    }
                    GameManager.SelectNextArmy();
                    break;
                case GameplayAction.SkipArmy: GameManager.QuitSelectedArmies(); break;
                case GameplayAction.Defend: GameManager.DefendSelectedArmies(); break;
                case GameplayAction.Search: GameManager.SearchLocation(); break;
                case GameplayAction.TakeItem: UnityManager.HandleItemPicker(true); break;
                case GameplayAction.DropItem: UnityManager.HandleItemPicker(false); break;
                case GameplayAction.Production: UnityManager.SetProductionMode(ProductionMode.SelectCity); break;
                case GameplayAction.ManageProduction: UnityManager.ShowProductionManagementPanelForCurrentPlayer(); break;
                case GameplayAction.EndTurn: GameManager.EndTurn(); break;
                case GameplayAction.Stack: UnityManager.HandleArmyPicker(); break;
                default: return false;
            }
            return true;
        }

        public GameManager GameManager { get => this.gameManager; set => this.gameManager = value; }
        public UnityManager UnityManager { get => this.unityManager; set => this.unityManager = value; }
        public InputHandler InputHandler { get => this.inputHandler; set => this.inputHandler = value; }
        public InputMode InputMode { get => this.inputMode; private set => this.inputMode = value; }

        public delegate void AnyKeyPressed();

        public AnyKeyPressed KeyPressed;

        public void Start()
        {
            this.UnityManager = UnityUtilities.GameObjectHardFind("UnityManager")
                .GetComponent<UnityManager>();
            this.GameManager = this.UnityManager.GetComponent<GameManager>();
            this.InputHandler = new InputHandler(this.UnityManager);
            WismUiInputAdapter.ConfigureGameEventSystem();

            // Mouse click timing
            this.mouseRightClickHoldTimer.Interval = 200;
            this.mouseRightClickHoldTimer.Elapsed += SingleRightClick;
        }

        public void Update()
        {
            // A halted context accepts only the recovery panel's own UI.
            if (!this.UnityManager.IsInitalized() || this.UnityManager.IsExecutionHalted)
            {
                return;
            }

            // Expected rejections return or notify inside the handlers; anything thrown here is an
            // invariant violation. Fault once with the phase and stack; never retry the input.
            try
            {
                HandleInput();
            }
            catch (Exception error)
            {
                this.UnityManager.FaultExecution(error, "Input:" + this.InputMode);
            }
        }

        private void SingleRightClick(object o, EventArgs e)
        {
            this.holdingRightButton = true;
        }

        public void SetInputMode(InputMode mode)
        {
            if (this.InputMode != mode) ResetPrimaryGesture();
            this.InputMode = mode;
        }

        private void ResetPrimaryGesture()
        {
            this.lastPressTime = float.NegativeInfinity;
            this.lastPressTile = null;
            this.lastPressWasSelection = false;
            this.pendingSelectAllTile = null;
        }

        private void OnDisable() => ResetPrimaryGesture();

        private void OnDestroy() => this.mouseRightClickHoldTimer.Dispose();

        public void SkipInput()
        {
            this.skipInput = true;
        }

        /// <summary>
        /// Process keyboard and mouse input, including single and double click handling
        /// </summary>
        private void HandleInput()
        {
            switch (this.InputMode)
            {
                case InputMode.Game:
                    HandleGameInput();
                    break;
                case InputMode.LocationPicker:
                    HandleLocationPicker();
                    break;
                case InputMode.ItemDropPicker:
                    HandleItemPicker(false);
                    break;
                case InputMode.ItemTakePicker:
                    HandleItemPicker(true);
                    break;
                case InputMode.SaveGamePicker:
                    HandleSaveLoadPicker(true);
                    break;
                case InputMode.LoadGamePicker:
                    this.unityManager.SaveLoadPicker.HandleTurnStartKeys();
                    HandleSaveLoadPicker(false);
                    break;
                case InputMode.WaitForKey:
                    HandleWaitForKey();
                    break;
                case InputMode.UI:
                // Handled by Event System
                default:
                    break;
            }
        }

        private void HandleWaitForKey()
        {
            if (this.KeyPressed != null &&
                WismUiInputAdapter.AnyKeyPressedThisFrame())
            {
                this.KeyPressed();
            }
        }

        private void HandleGameInput()
        {
            if (Game.IsInitialized() && Game.Current.GameState == GameState.GameOver &&
                this.unityManager.ExecutionMode == ExecutionMode.Running)
            {
                ResetPrimaryGesture();
                HandleInspectionInput();
                return;
            }
            if (!CanAcceptGameplayInput || this.skipInput ||
                this.unityManager.ExecutionMode != ExecutionMode.Running)
            {
                this.skipInput = false;
                ResetPrimaryGesture();
                return;
            }

            if (this.unityManager.ProductionMode == ProductionMode.SelectDestination)
            {
                ResetPrimaryGesture();
                if (WismUiInputAdapter.ItemPickerCancelPressed() || Input.GetMouseButtonDown(1))
                    this.unityManager.CancelProductionDestination();
                else if (WismUiInputAdapter.TryGetPrimaryPress(out var destinationPosition, out _))
                    HandlePrimaryPress(destinationPosition);
                return;
            }

            if (this.pendingSelectAllTile != null && Game.Current.ArmiesSelected())
            {
                var tile = this.pendingSelectAllTile;
                this.pendingSelectAllTile = null;
                if (Game.Current.GetSelectedArmies()[0].Tile == tile)
                {
                    this.LastPrimaryAction = this.InputHandler.HandleArmyClick(true, tile);
                    this.LastPrimaryActionFrame = Time.frameCount;
                }
            }

            if (WismUiInputAdapter.TryGetPrimaryPress(out var pressPosition, out var deviceId))
            {
                this.LastPrimaryDeviceId = deviceId;
                HandlePrimaryPress(pressPosition);
            }
            else
            {
                HandleKeyboard();
            }

            // Handle right-click (drag)
            if (Input.GetMouseButtonDown(1))
            {
                if (this.mouseRightClickHoldTimer.Enabled == false)
                {
                    this.mouseRightClickHoldTimer.Start();
                    // Wait for mouse up
                    return;
                }
            }
            else if (Input.GetMouseButtonUp(1))
            {
                this.mouseRightClickHoldTimer.Stop();

                if (!this.holdingRightButton)
                {
                    HandleRightClick();
                }

                this.holdingRightButton = false;
            }

            this.UnityManager.Draw();
        }

        private void HandleInspectionInput()
        {
            // A finished campaign permits navigation and persistence, never orders.
            if (WismUiInputAdapter.CapitalPressedThisFrame() && this.UnityManager.CanNavigateToCapital)
                this.UnityManager.GoToCapitol(Game.Current.GetCurrentPlayer());
            else if (WismUiInputAdapter.SavePressedThisFrame())
                RequestSave();
            else if (WismUiInputAdapter.ManagementOrLoadPressedThisFrame(out var shiftHeld) && shiftHeld)
                this.UnityManager.HandleSaveLoadPicker(false);
            else if (Input.GetKeyDown(KeyCode.Period) || Input.GetKeyDown(KeyCode.KeypadPeriod))
                this.UnityManager.ToggleMinimap();
            else if (Input.GetKeyDown(KeyCode.Slash))
                this.UnityManager.ToggleHelp();
            else if (Input.GetKeyDown(KeyCode.X))
            {
                this.UnityManager.GameMenu.RequestExit();
            }
        }

        private void HandleKeyboard()
        {
            // Army actions
            if (WismUiInputAdapter.StackPressedThisFrame())
            {
                this.TryExecuteGameplayAction(GameplayAction.Stack);
            }
            else if (Input.GetKeyDown(KeyCode.Period) ||
                     Input.GetKeyDown(KeyCode.KeypadPeriod))
            {
                this.UnityManager.ToggleMinimap();
            }
            else if (WismUiInputAdapter.NextArmyPressedThisFrame(out var deviceId))
            {
                if (!TryExecuteGameplayAction(GameplayAction.NextArmy)) return;
                this.LastPrimaryAction = "army.next";
                this.LastPrimaryActionFrame = Time.frameCount;
                this.LastPrimaryDeviceId = deviceId;
            }
            else if (WismUiInputAdapter.DefendPressedThisFrame())
            {
                TryExecuteGameplayAction(GameplayAction.Defend);
            }
            else if (Input.GetKeyDown(KeyCode.Q))
            {
                TryExecuteGameplayAction(GameplayAction.SkipArmy);
            }
            else if (WismUiInputAdapter.SearchPressedThisFrame())
            {
                TryExecuteGameplayAction(GameplayAction.Search);
            }
            else if (WismUiInputAdapter.DisbandPressedThisFrame())
            {
                this.UnityManager.GameMenu.RequestDisband();
            }
            // TODO: Add Find armies action

            // Hero actions
            else if (WismUiInputAdapter.ItemActionPressed(true))
            {
                TryExecuteGameplayAction(GameplayAction.TakeItem);
            }
            else if (WismUiInputAdapter.ItemActionPressed(false))
            {
                TryExecuteGameplayAction(GameplayAction.DropItem);
            }
            // Read-only Inventory/Find shortcuts are handled by the modal game menu in Update.

            // City actions
            else if (WismUiInputAdapter.ProductionPressedThisFrame())
            {
                TryExecuteGameplayAction(GameplayAction.Production);
            }
            else if (WismUiInputAdapter.RazePressedThisFrame())
            {
                this.GameManager.RazeCity();
            }
            else if (WismUiInputAdapter.BuildPressedThisFrame())
            {
                this.GameManager.Build();
            }

            // Game actions
            else if (WismUiInputAdapter.EndTurnPressedThisFrame())
            {
                TryExecuteGameplayAction(GameplayAction.EndTurn);
            }
            else if (WismUiInputAdapter.SavePressedThisFrame())
            {
                RequestSave();
            }
            else if (WismUiInputAdapter.ManagementOrLoadPressedThisFrame(out var shiftHeld))
            {
                switch (GameKeyboardShortcuts.ResolveLKey(shiftHeld))
                {
                    case GameKeyboardAction.OpenProductionManagement:
                        TryExecuteGameplayAction(GameplayAction.ManageProduction);
                        break;
                    case GameKeyboardAction.LoadGame:
                        this.UnityManager.HandleSaveLoadPicker(false);
                        break;
                }
            }
            else if (Input.GetKeyDown(KeyCode.Slash))
            {
                this.UnityManager.ToggleHelp();
            }
            else if (Input.GetKeyDown(KeyCode.X))
            {
                this.UnityManager.GameMenu.RequestExit();
            }
            // TODO: Remove temp debug code
            else if (Input.GetKeyDown(KeyCode.RightBracket))
            {
                // Toggle Djikstra pathing vs. A-Star pathing
                this.UnityManager.TogglePathing();

            }
            // TODO: Add resign action
            // TODO: Add change control action (human, AI)
            // TODO: Add reports actions (winning, cities, gold, etc.)

            // Navigation actions
            else if (WismUiInputAdapter.CapitalPressedThisFrame() && this.UnityManager.CanNavigateToCapital)
            {
                this.UnityManager.GoToCapitol(Game.Current.GetCurrentPlayer());
            }
            // TODO: Add center-on-selected (space?) action

            // TODO: Remove these Debug-only actions
            else if (Input.GetKeyDown(KeyCode.Comma))
            {
                this.UnityManager.GoToLocation();
            }
            else if (Input.GetKeyDown(KeyCode.Tab))
            {
                this.UnityManager.DebugManager.ToggleDebug();
            }
        }

        private void HandleRightClick()
        {
            // Cancel object selection
            if (Game.Current.GameState == GameState.SelectedArmy)
            {
                this.InputHandler.DeselectObject();
            }

            // Cancel city production selection
            if (this.UnityManager.ProductionMode == ProductionMode.SelectCity)
            {
                this.UnityManager.ProductionMode = ProductionMode.None;
            }
        }

        private void HandlePrimaryPress(Vector2 position)
        {
            this.LastPrimaryActionFrame = Time.frameCount;
            this.LastPrimaryAction = "rejected";
            this.pendingSelectAllTile = null;
            if (!CanAcceptGameplayInput) return;
            // Raycast this press, not the EventSystem's previous-frame mouse cache.
            this.pointerHits.Clear();
            if (EventSystem.current != null)
                EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current) { position = position }, this.pointerHits);
            bool overUi = this.pointerHits.Exists(hit => hit.module is UnityEngine.UI.GraphicRaycaster);
            if (!WismPointerRoutingPolicy.CanRouteToMap(
                overUi, this.InputMode == InputMode.Game))
            {
                ResetPrimaryGesture();
                return;
            }

            var camera = this.unityManager.GetMainCamera();
            Tile clickedTile = this.unityManager.WorldTilemap
                .GetTileAtScreenPosition(camera, position);
            if (clickedTile == null)
            {
                ResetPrimaryGesture();
                return;
            }

            // Production picking owns this click, including rejected destinations.
            // Never queue an army action beneath a city/destination picker.
            var productionMode = this.unityManager.ProductionMode;
            if (productionMode == ProductionMode.SelectCity || productionMode == ProductionMode.SelectDestination)
            {
                ResetPrimaryGesture();
                this.InputHandler.HandleCityClick(clickedTile);
                if (this.InputMode == InputMode.UI)
                    this.LastPrimaryAction = productionMode == ProductionMode.SelectCity
                        ? "production.select-city" : "production.select-destination";
                return;
            }

            bool repeatedPress = Time.unscaledTime - this.lastPressTime <= 0.4f &&
                (position - this.lastPressPosition).sqrMagnitude <= 25f;
            // A command-queue tick can outlast the double-click window. Preserve
            // the upgrade intent until the first selection has actually applied.
            if (repeatedPress && this.lastPressWasSelection && !Game.Current.ArmiesSelected())
            {
                var tile = this.lastPressTile;
                ResetPrimaryGesture();
                this.pendingSelectAllTile = tile;
                this.LastPrimaryAction = "army.select-all-pending";
                return;
            }
            bool selectAll = repeatedPress && this.lastPressWasSelection &&
                Game.Current.ArmiesSelected() && Game.Current.GetSelectedArmies()[0].Tile == this.lastPressTile;
            if (repeatedPress && !selectAll)
            {
                ResetPrimaryGesture();
                return;
            }
            // Selection may recenter the camera after the first press. Double-click
            // still upgrades that stack, never the newly exposed tile beneath it.
            if (selectAll) clickedTile = this.lastPressTile;
            this.lastPressPosition = position;
            this.lastPressTime = selectAll ? float.NegativeInfinity : Time.unscaledTime;
            this.lastPressTile = clickedTile;
            this.LastPrimaryAction = this.InputHandler.HandleArmyClick(selectAll, clickedTile);
            this.lastPressWasSelection = this.LastPrimaryAction == "army.select";
            this.InputHandler.HandleCityClick(clickedTile);
        }

        public InputMode GetInputMode()
        {
            return this.InputMode;
        }

        // Keyboard Save shares the menu's reattestation wait; without a menu it opens the picker as before.
        private void RequestSave()
        {
            if (this.UnityManager.GameMenu != null) this.UnityManager.GameMenu.RequestSave();
            else this.UnityManager.HandleSaveLoadPicker(true);
        }

        public void HandleSaveLoadPicker(bool isSaving)
        {
            var saveLoadPicker = this.unityManager.SaveLoadPicker;
            if (isSaving)
            {
                // Launch the SaveLoad picker
                if (saveLoadPicker.OkCancelResult == OkCancel.None)
                {
                    this.unityManager.NotifyUser("Saving the game...");
                    saveLoadPicker.Initialize(this.unityManager, true);
                    SetInputMode(InputMode.SaveGamePicker);
                }
                // Cancelled
                else if (saveLoadPicker.OkCancelResult == OkCancel.Cancel)
                {
                    saveLoadPicker.Clear();
                    SetInputMode(InputMode.Game);
                }
                // Save the game
                else if (saveLoadPicker.OkCancelResult == OkCancel.Ok)
                {
                    var fileName = String.Format(saveLoadPicker.DefaultFilenameFormat, saveLoadPicker.SelectedIndex + 1);
                    var saveName = saveLoadPicker.GetCurrentSaveName();
                    try
                    {
                        this.GameManager.SaveGame(fileName, saveName);
                    }
                    catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
                    {
                        Debug.LogWarning("Save failed: " + error.Message);
                        this.unityManager.NotifyUser("Could not save the game. Check disk space and write access, then try again.");
                    }
                    catch (InvalidOperationException error)
                    {
                        // No current permit: the state is mid-action, faulted, or not a committed human idle.
                        Debug.LogWarning("Save refused: " + error.Message);
                        this.unityManager.NotifyUser("Save unavailable right now. Finish the current action, then try again.");
                    }
                    finally
                    {
                        saveLoadPicker.Clear();
                        SetInputMode(InputMode.Game);
                    }
                }
            }
            else
            {
                // Launch the SaveLoad picker
                if (saveLoadPicker.OkCancelResult == OkCancel.None)
                {
                    this.unityManager.NotifyUser(this.unityManager.AwaitingInitialLoad
                        ? "Choose a saved game to load or cancel to return to setup."
                        : "Loading the game...");
                    saveLoadPicker.Initialize(this.unityManager, false);
                    SetInputMode(InputMode.LoadGamePicker);
                }
                // Cancelled
                else if (saveLoadPicker.OkCancelResult == OkCancel.Cancel)
                {
                    saveLoadPicker.Clear();
                    if (this.unityManager.AwaitingInitialLoad)
                    {
                        this.unityManager.CancelInitialLoad();
                        return;
                    }
                    SetInputMode(InputMode.Game);
                }
                // Load the game
                else if (saveLoadPicker.OkCancelResult == OkCancel.Ok)
                {
                    var filename = saveLoadPicker.GetCurrentFilename();
                    var turnStart = saveLoadPicker.HasChosenTurnStart;
                    // OK has closed the picker. During initial setup there is no live turn to advance.
                    // Keep the picker mode until the detached read completes. Only Update can apply it.
                    if (this.unityManager.AwaitingInitialLoad && !turnStart)
                    {
                        if (this.openingSlot == null)
                        {
                            this.unityManager.NotifyUser("Loading the game...");
                            this.openingSlot = Task.Run(() => PersistanceManager.ReadSlot(filename));
                            return;
                        }
                        if (!this.openingSlot.IsCompleted) return;
                    }
                    var failed = false;
                    var rejectedBeforeMutation = false;
                    try
                    {
                        if (turnStart)
                            this.GameManager.LoadPreparedGame(saveLoadPicker.ReadChosenTurnStart(this.unityManager));
                        else if (this.openingSlot != null)
                        {
                            var ready = this.openingSlot;
                            this.openingSlot = null;
                            this.GameManager.LoadPreparedGame(ready.GetAwaiter().GetResult());
                        }
                        else
                            this.GameManager.LoadGame(filename);
                    }
                    catch (GameManager.LoadMutationFailedException error)
                    {
                        failed = true;
                        if (this.unityManager.AwaitingInitialLoad)
                        {
                            // Initial setup has no live game to protect; the setup picker may retry.
                            Debug.LogWarning("Initial load failed after mutation: " + error);
                            this.unityManager.NotifyUser("Could not load the game. Check the save file and required world, then try again.");
                        }
                        else
                        {
                            // Globals were touched before the failure; restoration is best effort, so the
                            // live game is no longer trusted: halt and deny saves.
                            this.unityManager.FaultExecution(error, "LoadGame:mutation");
                        }
                    }
                    catch (Exception error) when (error is IOException || error is InvalidDataException || error is UnauthorizedAccessException ||
                        error is Newtonsoft.Json.JsonException)
                    {
                        // Read and preflight failures precede any mutation; the healthy game continues.
                        failed = true;
                        rejectedBeforeMutation = true;
                        Debug.LogWarning("Load failed: " + error);
                        this.unityManager.NotifyUser("{0}", error is Wism.Client.Data.SaveCompatibilityException
                            ? error.Message
                            : "Could not load the game. Check the save file and required world, then try again.");
                    }
                    finally
                    {
                        saveLoadPicker.Clear();
                        if (rejectedBeforeMutation && (this.unityManager.AwaitingInitialLoad || turnStart) && !this.unityManager.IsExecutionHalted)
                        {
                            // Keep the refusal visible. Opening through the normal command would replace it
                            // with the loading notice, and cancelling would unload the scene.
                            saveLoadPicker.Initialize(this.unityManager, false);
                            if (turnStart) saveLoadPicker.ShowTurnStarts();
                            SetInputMode(InputMode.LoadGamePicker);
                        }
                        else if (failed && this.unityManager.AwaitingInitialLoad)
                            this.unityManager.CancelInitialLoad();
                        else if (!this.unityManager.IsExecutionHalted) SetInputMode(InputMode.Game);
                    }
                }
            }
        }

        private void HandleItemPicker(bool takingItems)
        {
            if (!Game.Current.ArmiesSelected())
            {
                this.unityManager.NotifyUser("You must have a hero selected for that!");
                SetInputMode(InputMode.Game);
                return;
            }

            Army army = Game.Current.GetSelectedArmies()
                .Find(army => army is Hero);
            if (army == null)
            {
                this.unityManager.NotifyUser("You must have a hero selected for that!");
                SetInputMode(InputMode.Game);
                return;
            }

            Hero hero = (Hero)army;
            var picker = this.unityManager.ItemPicker;
            var available = takingItems ? hero.Tile.Items : hero.Items;
            if (picker.OkCancelResult == OkCancel.None)
            {
                if (available == null || available.Count == 0)
                {
                    this.unityManager.NotifyUser(takingItems ? "No items here!" : "No items to drop!");
                    SetInputMode(InputMode.Game);
                    return;
                }
                if (takingItems && available.Count == 1)
                {
                    this.GameManager.TakeItems(hero, new List<Artifact> { available[0] });
                    SetInputMode(InputMode.Game);
                    return;
                }
                picker.Initialize(this.unityManager, new List<MapObject>(available),
                    takingItems ? "Take an item" : "Drop an item", takingItems ? "Take" : "Drop", hero.DisplayName);
            }
            else if (picker.OkCancelResult == OkCancel.Cancel)
            {
                picker.Clear();
                SetInputMode(InputMode.Game);
            }
            else if (picker.OkCancelResult == OkCancel.Ok)
            {
                var item = picker.GetSelectedItem() as Artifact;
                if (item != null && available != null && available.Contains(item))
                {
                    var chosen = new List<Artifact> { item };
                    if (takingItems) this.GameManager.TakeItems(hero, chosen);
                    else this.GameManager.DropItems(hero, chosen);
                }
                picker.Clear();
                SetInputMode(InputMode.Game);
            }
        }

        private void HandleLocationPicker()
        {
            var itemPicker = this.unityManager.ItemPicker;
            List<MapObject> itemsToPick;

            // Launch the location picker
            if (itemPicker.OkCancelResult == OkCancel.None)
            {
                if (Game.Current.ArmiesSelected())
                {
                    this.gameManager.DeselectArmies();
                }
                this.unityManager.NotifyUser("Goto location...");
                itemsToPick = new List<MapObject>(World.Current.GetLocations());
                itemPicker.Initialize(this.unityManager, itemsToPick);
            }
            // Cancelled
            else if (itemPicker.OkCancelResult == OkCancel.Cancel)
            {
                itemPicker.Clear();
                SetInputMode(InputMode.Game);
            }
            // Center on the location chosen
            else if (itemPicker.OkCancelResult == OkCancel.Ok)
            {
                var item = itemPicker.GetSelectedItem();
                itemPicker.Clear();

                this.unityManager.NotifyUser("Going to " + item.DisplayName);
                this.InputHandler.CenterOnTile(((Location)item).Tile);
                SetInputMode(InputMode.Game);
            }
            // User is still selecting the item
            else
            {
                // Do nothing
            }

        }
    }
}
