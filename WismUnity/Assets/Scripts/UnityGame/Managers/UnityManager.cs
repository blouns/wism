using Assets.Scripts.CommandProcessors;
using Assets.Scripts.Telemetry;
using Assets.Scripts.Persistance.Entities;
using Assets.Scripts.Tilemaps;
using Assets.Scripts.UI;
using Assets.Scripts.UnityGame.Persistance.Entities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Wism.Client.AI.CommandProviders;
using Wism.Client.AI.Framework;
using Wism.Client.AI.Services;
using Wism.Client.AI.Strategic;
using Wism.Client.AI.Tactical;
using Wism.Client.Api.Telemetry;
using Wism.Client.CommandProcessors; // Updated
using Wism.Client.Commands;
using Wism.Client.Commands.Armies;
using Wism.Client.Commands.Cities;
using Wism.Client.Commands.Games;
using Wism.Client.Commands.Players;
using Wism.Client.Controllers; // Updated
using Wism.Client.Core;
using Wism.Client.Core.Telemetry;
using Wism.Client.MapObjects;
using Wism.Client.Pathing;
using Wism.Client.Persistence;
using Wism.Companion.Shared.Events;
using IWismLogger = Wism.Client.Common.IWismLogger;
using GameLog = Wism.Client.Common.Log;

namespace Assets.Scripts.Managers
{
    /// <summary>
    /// Unity game is the primary GameObject and bridge to the Unity UI and WISM API via GameManager
    /// </summary>
    public class UnityManager : MonoBehaviour
    {
        private int lastCommandId = 0;
        private IWismLogger logger;
        private ControllerProvider provider;
        private List<ICommandProcessor> commandProcessors;

        // Bootstrapping
        private static UnityNewGameEntity gameSettings;
        public bool AwaitingInitialLoad { get; private set; }

        // Telemetry
        private IMapSnapshotBroadcaster snapshotBroadcaster;
        private UnitySocketTelemetryPublisher socketTelemetryPublisher;
        private float nextSnapshotTime = 0f;
        private const float snapshotInterval = 0.5f; // in seconds

        // Game managers
        [SerializeField]
        private WorldTilemap worldTilemap;
        private InputManager inputManager;
        private DebugManager debugManager;
        private GameManager gameManager;
        private ArmyManager armyManager;

        // UI panels
        [SerializeField]
        private GameObject warPanelPrefab;
        [SerializeField]
        private WarPanel warPanel;
        [SerializeField]
        private GameObject armyPickerPrefab;
        private ArmyPicker armyPicker;
        [SerializeField]
        private GameObject itemPickerPrefab;

        private ItemPicker itemPicker;
        [SerializeField]
        private GameObject saveLoadPickerPrefab;
        private SaveLoadPicker saveLoadPicker;
        private GameObject productionPanel;

        // UI elements
        public GameObject SelectedBoxPrefab;
        private SelectedArmyBox selectedArmyBox;
        private Camera mainCamera;
        private Camera minimapCamera;
        private RenderTexture ownedMinimapTexture;
        private RectTransform minimapPanel;
        private Vector2Int minimapViewport;
        private Vector2 minimapParentSize;
        private CameraFollow cameraFollow;

        private bool isInitialized;
        private bool showDebugError = false;
        private ExecutionMode executionMode;
        private ProductionMode productionMode;
        private bool interactiveUI = true;
        private bool runAiBeforeInitialHumanTurn;
        private bool repaintCityTilesAfterNewGame;

        // AI
        private AdaptaCommandProvider adaptaProvider;
        private IEnumerator<bool> activeAiPlan;
        private PlaytestPerformance planRecorder;
        private readonly System.Diagnostics.Stopwatch planTimer = new System.Diagnostics.Stopwatch();
        private int lastPlanFrame = -1;
        // A soft limit between modules. Never interrupt a module or expose a partial queue.
        private const double PlanningSliceMs = 8d;
        private float nextAiGenerationTime;
        private const float AiGenerationRetryDelaySeconds = 0.05f;
        private const double SlowAiGenerationWarningMs = 250d;

        // Recovery: this manager is the sole execution owner that attests save integrity.
        private RecoverySavePolicy.ExecutionEpoch currentEpoch;
        private RecoverySavePolicy.ExecutionEpoch pendingRebuild;
        private RecoverySavePolicy.ExecutionEpoch attestedEpoch;
        private Command executingCommand;
        private bool recoveringFromFault;
        private bool humanStartupPending;
        private bool restoredTurnPending;
        // The turn-1 production panel issues orders, so it opens only after the checkpoint resolves.
        private Player pendingStartupProductionPlayer;
        private RecoveryPanel recoveryPanel;
        private static RecoverySavePolicy SaveAuthorization => PersistanceManager.SaveAuthorization;
        public bool IsExecutionHalted { get; private set; }
        public string FaultDiagnosticId { get; private set; }
        public string FaultSummary { get; private set; }
        public bool AwaitingTurnCheckpoint => this.humanStartupPending || this.restoredTurnPending;
        public bool HasPendingContextRebuild => this.pendingRebuild != null;

        public List<Army> CurrentAttackers { get; set; }
        public List<Army> CurrentDefenders { get; set; }

        public GameManager GameManager { get => this.gameManager; set => this.gameManager = value; }
        public WorldTilemap WorldTilemap { get => this.worldTilemap; set => this.worldTilemap = value; }
        public WarPanel WarPanel { get => this.warPanel; set => this.warPanel = value; }
        public ProductionMode ProductionMode { get => this.productionMode; set => this.productionMode = value; }
        public ExecutionMode ExecutionMode { get => this.executionMode; set => this.executionMode = value; }
        public InputManager InputManager { get => this.inputManager; set => this.inputManager = value; }
        public ItemPicker ItemPicker { get => this.itemPicker; set => this.itemPicker = value; }
        public SaveLoadPicker SaveLoadPicker { get => this.saveLoadPicker; set => this.saveLoadPicker = value; }
        public int LastCommandId { get => this.lastCommandId; set => this.lastCommandId = value; }
        public DebugManager DebugManager { get => this.debugManager; set => this.debugManager = value; }
        public bool InteractiveUI { get => this.interactiveUI; set => this.interactiveUI = value; }
        public bool ShowAiCombat { get; set; } = true;
        private readonly Dictionary<string, UnityPlayerEntity> pendingPlayerControls = new Dictionary<string, UnityPlayerEntity>(StringComparer.Ordinal);

        public UnityPlayerEntity[] GetPendingPlayerControls() => this.pendingPlayerControls.Values
            .Where(choice => Game.IsInitialized() && Game.Current.Players.Any(player => player.Clan.ShortName == choice.ClanName && !player.IsDead))
            .OrderBy(choice => choice.ClanName, StringComparer.Ordinal).Select(CloneControl).ToArray();

        private static UnityPlayerEntity CloneControl(UnityPlayerEntity choice) => new UnityPlayerEntity
            { ClanName = choice.ClanName, IsHuman = choice.IsHuman, AiDifficulty = choice.AiDifficulty };

        internal void RestorePendingPlayerControls(UnityPlayerEntity[] choices)
        {
            this.pendingPlayerControls.Clear();
            foreach (var choice in choices ?? Array.Empty<UnityPlayerEntity>())
                this.pendingPlayerControls.Add(choice.ClanName, CloneControl(choice));
        }

        public bool QueuePlayerControl(string clanName, bool human, AiDifficultyTier difficulty)
        {
            if (!Game.IsInitialized() || this.ExecutionMode != ExecutionMode.Running || Game.Current.GameState == GameState.GameOver ||
                !Enum.IsDefined(typeof(AiDifficultyTier), difficulty)) return false;
            var player = Game.Current.Players.FirstOrDefault(value => value.Clan.ShortName == clanName && !value.IsDead);
            if (player == null) return false;
            // Persisted control choices are state: invalidate any save permit first.
            if (!TryBeginTransitionOutsideQueue()) return false;
            if (player.IsHuman == human && player.AiDifficulty == difficulty)
                this.pendingPlayerControls.Remove(clanName);
            else
                this.pendingPlayerControls[clanName] = new UnityPlayerEntity { ClanName = clanName, IsHuman = human, AiDifficulty = difficulty };
            return true;
        }

        internal void ApplyPlayerControlAtTurnStart(Player player)
        {
            if (Game.Current.GameState != GameState.StartingTurn || Game.Current.GetCurrentPlayer() != player ||
                !this.pendingPlayerControls.TryGetValue(player.Clan.ShortName, out var choice)) return;
            this.pendingPlayerControls.Remove(player.Clan.ShortName);
            if (player.IsDead) return;
            player.IsHuman = choice.IsHuman;
            player.AiDifficulty = choice.AiDifficulty.Value;
            this.InputManager.SetInputMode(player.IsHuman ? InputMode.Game : InputMode.AITurn);
        }
        private bool soundEnabled = true;
        public bool SoundEnabled
        {
            get => this.soundEnabled;
            set
            {
                this.soundEnabled = value;
                AudioListener.volume = value && !RequiresSilentAudio(Application.isBatchMode, Environment.GetCommandLineArgs()) ? 1f : 0f;
            }
        }

        public static bool RequiresSilentAudio(bool batchMode, string[] arguments) => batchMode ||
            Array.Exists(arguments ?? Array.Empty<string>(), argument =>
                string.Equals(argument, "-wism-mute-audio", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(argument, "-noaudio", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(argument, "-runTests", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(argument, "-wism-autoplay", StringComparison.OrdinalIgnoreCase));
        private bool observeAiMovement = true;
        public bool ObserveAiMovement
        {
            get => this.observeAiMovement;
            set
            {
                this.observeAiMovement = value;
                if (!value && Game.IsInitialized() && !Game.Current.GetCurrentPlayer().IsHuman && this.cameraFollow != null)
                    this.cameraFollow.target = null;
            }
        }
        public WismGameMenu GameMenu { get; private set; }
        public CampaignPresentation CampaignPresentation { get; private set; }

        public void Start()
        {
            try
            {
                Initialize(gameSettings);
            }
            catch (Exception error)
            {
                FaultExecution(error, "Initialize");
            }
        }

        public static void SetNewGameSettings(UnityNewGameEntity settings)
        {
            gameSettings = settings;
        }

        internal bool IsInitalized()
        {
            bool result = true;

            if (!Game.IsInitialized() ||
                !this.isInitialized ||
                this.ExecutionMode == ExecutionMode.NotStarted)
            {
                if (this.showDebugError)
                {
                    Debug.LogError("Game not initialized");
                    this.DebugManager.LogInformation("Failed to initialize");
                    this.showDebugError = false;
                }

                result = false;
            }

            return result;
        }

#if UNITY_EDITOR
        public void InitializeEditor()
        {
            IntializeWismApi();

            this.DebugManager.LogInformation("Editor initialization complete");

            this.isInitialized = true;
            this.ExecutionMode = ExecutionMode.Editor;
        }
#endif

        public void Initialize(UnityNewGameEntity gameSettings)
        {
            if (gameSettings == null)
            {
                gameSettings = UnityGameFactory.CreateDefaultGameSettings();
            }

            this.runAiBeforeInitialHumanTurn = gameSettings.IsNewGame && gameSettings.InteractiveUI;
            this.repaintCityTilesAfterNewGame = gameSettings.IsNewGame;
            this.AwaitingInitialLoad = !gameSettings.IsNewGame;

            // A fault survives scene loads in the static policy; only a completed rebuild clears it.
            // A recovery load must succeed to clear it; a fresh new game replaces all state.
            this.recoveringFromFault = SaveAuthorization.IsFaulted && this.AwaitingInitialLoad;
            this.pendingRebuild = this.currentEpoch = SaveAuthorization.BeginContextRebuild();
            this.attestedEpoch = null;

            IntializeWismApi();            
            InitializeCommandProcessors();
            InitializeUI();
            InitializeWismGame(gameSettings);
            InitializeAI();
            InitializeSnapshotBroadcaster();
            
            this.DebugManager.LogInformation("Initialization complete");

            this.isInitialized = true;
            this.ExecutionMode = ExecutionMode.Bootstrap;
            if (this.AwaitingInitialLoad) StartCoroutine(OpenInitialLoadPicker(gameSettings.LoadFilename, gameSettings.PreparedLoadSnapshot));
        }

        private System.Collections.IEnumerator OpenInitialLoadPicker(string filename, UnityGameEntity preparedSnapshot)
        {
            yield return null;
            if (preparedSnapshot == null && string.IsNullOrWhiteSpace(filename)) this.InputManager.HandleSaveLoadPicker(false);
            else
            {
                try
                {
                    if (preparedSnapshot != null) this.GameManager.LoadTransferredGame(preparedSnapshot);
                    else this.GameManager.LoadGame(filename);
                }
                catch (GameManager.LoadMutationFailedException error) when (!this.recoveringFromFault)
                {
                    // Initial setup has no live game to protect, so the picker may retry (v2 routing).
                    Debug.LogWarning("Initial load failed after mutation: " + error);
                    this.InputManager.HandleSaveLoadPicker(false);
                    NotifyUser("Could not load the game. Choose another save or cancel to return to setup.");
                }
                catch (Exception error) when (!this.recoveringFromFault && (error is System.IO.IOException || error is System.IO.InvalidDataException || error is UnauthorizedAccessException ||
                    error is Newtonsoft.Json.JsonException))
                {
                    Debug.LogWarning("Initial load failed: " + error);
                    this.InputManager.HandleSaveLoadPicker(false);
                    NotifyUser("{0}", error is Wism.Client.Data.SaveCompatibilityException ? error.Message :
                        "Could not load the game. Choose another save or cancel to return to setup.");
                }
                catch (Exception error)
                {
                    // Recovery loads, and unexpected failures, stay halted behind the recovery panel.
                    FaultExecution(error, "InitialLoad");
                }
            }
        }

        public void CancelInitialLoad()
        {
            if (!this.AwaitingInitialLoad) return;
            this.ExecutionMode = ExecutionMode.NotStarted;
            SetNewGameSettings(null);
            Game.Unload();
            UnityEngine.SceneManagement.SceneManager.LoadScene("GameSetup");
        }

        private void InitializeAI()
        {
            CancelAiPlan();
            //var aiPlayer = Game.Current.Players.FirstOrDefault(p => !p.IsHuman);
            //if (aiPlayer == null)
            //{
            //    // No AI player found, skipping AI initialization
            //    return;
            //}

            this.adaptaProvider = WarlordsClassicAiFactory.CreateCommandProvider(this.provider, this.logger,
                timingSink: PlaytestPerformance.Instance == null ? null : PlaytestPerformance.Instance.Timing);
            this.DebugManager.LogInformation($"ADAPTA AI initialized.");
        }

        private void InitializeSnapshotBroadcaster()
        {
            var builder = new MapSnapshotBuilder();
            var telemetryContext = CreateTelemetryContext();
            this.socketTelemetryPublisher?.Dispose();
            this.socketTelemetryPublisher = new UnitySocketTelemetryPublisher(
                this.GameManager.LoggerFactory,
                telemetryContext,
                new NamedPipeSnapshotPublisher(this.GameManager.LoggerFactory, telemetryContext));
            var emitter = new MapSnapshotEmitter(
                this.GameManager.LoggerFactory,
                telemetryContext,
                this.socketTelemetryPublisher);
            this.snapshotBroadcaster = new UnityMapSnapshotBroadcaster(builder, emitter,
                () => this.socketTelemetryPublisher.NeedsInfluenceSnapshot,
                () => this.socketTelemetryPublisher.NeedsInfluenceSnapshot);
        }

        private void OnDestroy()
        {
            CancelAiPlan();
            this.commandProcessors?.OfType<StartTurnProcessor>().FirstOrDefault()?.CancelAnnouncement(clearNotification: false);
            this.commandProcessors?.OfType<EndTurnProcessor>().FirstOrDefault()?.CancelPresentation(clearNotification: false);
            this.commandProcessors?.OfType<HireHeroProcessor>().FirstOrDefault()?.CancelPresentation();
            this.socketTelemetryPublisher?.Dispose();
            if (this.ownedMinimapTexture != null)
            {
                this.ownedMinimapTexture.Release();
                Destroy(this.ownedMinimapTexture);
            }
        }

        private static TelemetryContext CreateTelemetryContext()
        {
            var instanceId = System.Diagnostics.Process.GetCurrentProcess().Id.ToString();
            var sourceName = string.IsNullOrWhiteSpace(Application.productName)
                ? "WismUnity"
                : Application.productName;

            return new TelemetryContext
            {
                ChannelId = $"unity:{sourceName}:{instanceId}",
                SessionId = $"unity:{Guid.NewGuid():N}",
                SourceKind = "Unity",
                SourceName = sourceName,
                InstanceId = instanceId,
                StartedAtUtc = DateTime.UtcNow
            };
        }

        private void InitializeWismGame(UnityNewGameEntity gameSettings)
        {
            if (gameSettings == null)
            {
                throw new ArgumentNullException(nameof(gameSettings));
            }


            if (gameSettings.IsNewGame)
            {
                this.DebugManager.LogInformation("Starting a new game...");
                GetComponent<UnityGameFactory>().CreateGame(gameSettings);
            }
            else
            {
                this.DebugManager.LogInformation("Loading a game...");
                // The picker needs a placeholder. A scene transfer already has a
                // snapshot and must not paint this scene using the previous root.
                if (gameSettings.PreparedLoadSnapshot == null)
                    GetComponent<UnityGameFactory>().LoadNewGame();
            }

        }

        private void InitializeUI()
        {
            SetTime(this.GameManager.StandardTime);
            SetupCameras();

            this.armyManager = GetComponent<ArmyManager>();
            this.inputManager = GetComponent<InputManager>();

            this.WarPanel = this.warPanelPrefab.GetComponent<WarPanel>();
            this.armyPicker = this.armyPickerPrefab.GetComponent<ArmyPicker>();
            this.ItemPicker = this.itemPickerPrefab.GetComponent<ItemPicker>();
            this.SaveLoadPicker = this.saveLoadPickerPrefab.GetComponent<SaveLoadPicker>();
            this.productionPanel = UnityUtilities.GameObjectHardFind("CityProductionPanel");
            this.GameMenu = GetComponent<WismGameMenu>() ?? gameObject.AddComponent<WismGameMenu>();
            this.GameMenu.Initialize(this);
            this.CampaignPresentation = GetComponent<CampaignPresentation>() ?? gameObject.AddComponent<CampaignPresentation>();
            this.CampaignPresentation.Initialize(this);
            this.DebugManager.LogInformation("Initialized UI");
        }

        private void InitializeCommandProcessors()
        {
            this.commandProcessors = new List<ICommandProcessor>()
            {
                // General processors
                new SelectArmyProcessor(this.GameManager.LoggerFactory, this),
                new ItemTransferProcessor(this),
                
                // Battle processors
                new PrepareForBattleProcessor(this.GameManager.LoggerFactory, this),
                new BattleProcessor(this.GameManager.LoggerFactory, this),
                new CompleteBattleProcessor(this.GameManager.LoggerFactory, this),
                
                // Turn processors
                new StartTurnProcessor(this.GameManager.LoggerFactory, this),
                new RecruitHeroProcessor(this.GameManager.LoggerFactory, this),
                new HireHeroProcessor(this.GameManager.LoggerFactory, this),
                new RenewProductionProcessor(this.GameManager.LoggerFactory, this),
                new EndTurnProcessor(this.GameManager.LoggerFactory, this),

                // Search processors
                new SearchTempleProcessor(this.GameManager.LoggerFactory, this),
                new SearchRuinsProcessor(this.GameManager.LoggerFactory, this),
                new SearchLibraryProcessor(this.GameManager.LoggerFactory, this),
                new SearchSageProcessor(this.GameManager.LoggerFactory, this),

                // City processors
                new BuildCityDefensesProcessor(this.GameManager.LoggerFactory, this),
                new RazeCityDefensesProcessor(this.GameManager.LoggerFactory, this),
                new TowerConstructionProcessor(this),
                new RazeTowerProcessor(this.GameManager.LoggerFactory, this),

                // Game processors
                new LoadGameProcessor(this.GameManager.LoggerFactory, this),

                // Default processor
                new StandardProcessor(this.GameManager.LoggerFactory)
            };
            this.DebugManager.LogInformation("Initialized Command Processors");
        }

        private void IntializeWismApi()
        {
            this.GameManager = GetComponent<GameManager>();
            this.GameManager.Initialize();
            this.logger = this.GameManager.LoggerFactory.CreateLogger();
            this.provider = this.GameManager.ControllerProvider;

            this.DebugManager = GetComponent<DebugManager>();
            this.DebugManager.Initialize(this.GameManager.LoggerFactory);
            this.DebugManager.LogInformation("Initialized GameManager: " + this.GameManager.ModPath);
        }

        /// <summary>
        /// Resets the game state for new games, game loads.
        /// </summary>
        public void Reset()
        {
            // LoadLastSnapshot has restored the camera. Discard the previous
            // selection or scene target before LateUpdate can snap back to it.
            this.cameraFollow.ResetCamera();
            this.cameraFollow.target = null;
            this.commandProcessors?.OfType<StartTurnProcessor>().FirstOrDefault()?.CancelAnnouncement();
            this.commandProcessors?.OfType<EndTurnProcessor>().FirstOrDefault()?.CancelPresentation();
            this.commandProcessors?.OfType<HireHeroProcessor>().FirstOrDefault()?.CancelPresentation();
            this.GameMenu?.ResetForGame();
            this.CampaignPresentation?.ResetForGame();
            this.CampaignResultText = null;
            this.presentedCompletedGame = null;
            this.nextAiGenerationTime = 0f;
            this.InputManager.CompleteEndTurn();
            this.InputManager.SetInputMode(InputMode.Game);
            this.armyManager.Reset();
            GetComponent<CityManager>().Reset();
            GetComponent<ItemManager>().Reset();
            ConfigureWorldCameras();
            if (this.AwaitingInitialLoad)
            {
                this.AwaitingInitialLoad = false;
                InitializeSelectedArmyBox();
                this.ExecutionMode = ExecutionMode.Running;
            }
            NotifyUser("Game loaded successfully!");
        }

        internal void TogglePathing()
        {
            if (Game.Current.PathingStrategy is DijkstraPathingStrategy)
            {
                Game.Current.PathingStrategy = new AStarPathingStrategy();
                Debug.Log("Switched to A* Pathing Strategy");
            }
            else
            {
                Game.Current.PathingStrategy = new DijkstraPathingStrategy();
                Debug.Log("Switched to Dijkstra Pathing Strategy");
            }
        }

        // End Turn can advance to a defeated clan before a surrender is accepted.
        // The result identifies the winner without changing the scheduled turn.
        private static Player CompletedWinner()
        {
            var game = Game.Current;
            var result = game.VictoryOutcome;
            if (game.GameState != GameState.GameOver || result == null || result.IsInferred ||
                (result.OutcomeKind != VictoryOutcomeKind.InspectionMode && result.OutcomeKind != VictoryOutcomeKind.Conquest) ||
                string.IsNullOrWhiteSpace(result.WinnerClanShortName) || result.WinnerClanShortName == "Neutral")
                return null;

            Player winner = null;
            foreach (var player in game.Players)
            {
                if (player?.Clan?.ShortName != result.WinnerClanShortName) continue;
                if (winner != null || player.IsDead) return null;
                winner = player;
            }
            return winner;
        }

        private static City NavigationCapital(Player requested)
        {
            if (requested == null || !Game.IsInitialized()) return null;
            if (Game.Current.GameState == GameState.GameOver &&
                Game.Current.VictoryOutcome?.OutcomeKind == VictoryOutcomeKind.InspectionMode)
                requested = CompletedWinner();
            var capital = requested?.Capitol;
            return capital != null && capital.Player == requested && capital.Tile?.City == capital ? capital : null;
        }

        public void GoToCapitol(Player player)
        {
            if (!this.InteractiveUI)
            {
                return;
            }

            var inputManager = GetComponent<InputManager>();
            var inputHandler = inputManager != null ? inputManager.InputHandler : null;
            var capital = NavigationCapital(player);
            if (inputHandler == null || capital == null)
            {
                Debug.LogWarning("Cannot center camera on capitol because the interactive camera target is unavailable.");
                return;
            }

            // Navigation must not repurpose the selected-army highlight or enqueue an order.
            this.cameraFollow.ResetCamera();
            this.cameraFollow.target = null;
            this.cameraFollow.SetCameraTarget(this.WorldTilemap.ConvertGameToUnityVector(capital.X, capital.Y));
        }

        public bool CanNavigateToCapital => this.InteractiveUI && this.ExecutionMode == ExecutionMode.Running &&
            Game.IsInitialized() && NavigationCapital(Game.Current.GetCurrentPlayer()) != null;

        public void NavigateToHero(Hero hero)
        {
            if (!this.InteractiveUI || this.ExecutionMode != ExecutionMode.Running || !Game.IsInitialized() ||
                hero == null || hero.IsDead || hero.Tile == null || hero.Player != Game.Current.GetCurrentPlayer() ||
                !hero.Player.GetArmies().Contains(hero) || this.InputManager.EndTurnPending) return;
            var map = World.Current.Map;
            if (hero.Tile.X < 0 || hero.Tile.Y < 0 || hero.Tile.X >= map.GetLength(0) ||
                hero.Tile.Y >= map.GetLength(1) || map[hero.Tile.X, hero.Tile.Y] != hero.Tile) return;
            this.cameraFollow.ResetCamera();
            this.cameraFollow.target = null;
            this.cameraFollow.SetCameraTarget(this.WorldTilemap.ConvertGameToUnityVector(hero.Tile.X, hero.Tile.Y));
        }

        public void GoToLocation()
        {
            this.inputManager.SetInputMode(InputMode.LocationPicker);
        }

        private void LateUpdate()
        {
            var viewport = new Vector2Int(Screen.width, Screen.height);
            if (this.minimapPanel != null && this.minimapPanel.parent is RectTransform parent &&
                (viewport != this.minimapViewport || parent.rect.size != this.minimapParentSize))
            {
                DockMinimapToViewport(this.minimapPanel);
                this.minimapViewport = viewport;
                this.minimapParentSize = parent.rect.size;
            }

            if (this.ExecutionMode != ExecutionMode.Running || this.IsExecutionHalted ||
                this.inputManager == null || this.inputManager.InputMode != InputMode.Game ||
                !Game.IsInitialized() || Game.Current.GetCurrentPlayer()?.IsHuman != true)
                return;

            // Complete only front-of-queue selection work before rendering.
            // Two commands allow a deselect/select pair, never skipping a game action.
            bool changed = false;
            try
            {
                for (int i = 0; i < 2; i++)
                {
                    if (Game.Current.GameState != GameState.Ready && Game.Current.GameState != GameState.SelectedArmy)
                        break;
                    int next = this.LastCommandId + 1;
                    if (!this.provider.CommandController.CommandExists(next)) break;
                    var command = this.provider.CommandController.GetCommand(next);
                    if (!(command is SelectArmyCommand || command is DeselectArmyCommand || command is SelectNextArmyCommand))
                        break;
                    DoTasks();
                    if (this.LastCommandId < next) break;
                    changed = true;
                }
                if (changed && !this.IsExecutionHalted) Draw();
            }
            catch (Exception error)
            {
                FaultExecution(error, "LateUpdate");
            }
        }

        private Game presentedCompletedGame;
        public string CampaignResultText { get; private set; }

        private void PresentCompletedCampaign()
        {
            if (ReferenceEquals(this.presentedCompletedGame, Game.Current))
                return;

            this.presentedCompletedGame = Game.Current;
            this.InputManager.CompleteEndTurn();
            this.InputManager.SetInputMode(InputMode.Game);
            var winner = Game.Current.VictoryOutcome?.WinnerClanDisplayName;
            this.CampaignResultText = string.IsNullOrEmpty(winner)
                ? "The war is over. You may inspect the realm."
                : $"{winner} have won the war. You may inspect the realm.";
            LogInformation(this.CampaignResultText);
            var notification = GameObject.FindGameObjectWithTag("NotificationBox")?.GetComponent<NotificationBox>();
            if (notification != null)
                notification.Notify(this.CampaignResultText, double.PositiveInfinity);
            this.CampaignPresentation?.PresentVictory();
        }

        public void FixedUpdate()
        {
            // A halted context never re-executes the failed command or floods the log.
            if (this.IsExecutionHalted) return;
            try
            {
                FixedUpdateCore();
                if (this.isInitialized && this.standardPlaybackInterval > FastAiInterval)
                    RefreshAiPlayback();
            }
            catch (Exception ex)
            {
                FaultExecution(ex, "FixedUpdate:" + this.ExecutionMode);
            }
        }

        private void FixedUpdateCore()
        {
            if (this.activeAiPlan != null && (!Game.IsInitialized() || Game.Current.GameState == GameState.GameOver ||
                Game.Current.GetCurrentPlayer()?.IsHuman != false || this.ExecutionMode != ExecutionMode.Running ||
                this.AwaitingInitialLoad || this.provider.CommandController.CommandExists(this.LastCommandId + 1)))
                CancelAiPlan();
            // A viewer can join while the human is idle, a menu is open, or play has ended.
            // Only the game thread may read the live world; socket threads merely request it.
            if (this.isInitialized && !this.AwaitingInitialLoad && this.ExecutionMode == ExecutionMode.Running
                && this.socketTelemetryPublisher != null && this.socketTelemetryPublisher.ConsumeSnapshotRequest())
                EmitSnapshot(true);
            if (this.GameMenu != null && this.GameMenu.IsOpen) return;
            // The loader's placeholder world must never start a turn or run AI.
            // Only the queued load command may replace it with playable state.
            if (this.AwaitingInitialLoad)
            {
                if (this.isInitialized) DoTasks();
                return;
            }
            {
                switch (this.ExecutionMode)
                {
                    // Bootstrap game
                    case ExecutionMode.Bootstrap:
                        CompleteNewGameRebuildIfReady();
                        DoTasks();
                        ConfigureWorldCameras();
                        RepaintCityTilesAfterNewGameIfReady();
                        MoveInitialTurnToAiBeforeHumanHandoff();
                        this.ExecutionMode = ExecutionMode.Starting;
                        break;

                    case ExecutionMode.Starting:
                        InitializeSelectedArmyBox();

                        // Start first turn
                        this.GameManager.StartTurn(Game.Current.GetCurrentPlayer());
                        this.ExecutionMode = ExecutionMode.Running;
                        break;

                    // Standard game loop
                    case ExecutionMode.Running:
                        // After a slow frame Unity can call FixedUpdate repeatedly before
                        // drawing. Keep the hidden turn's work bounded across those calls.
                        // Manual stepping, visible turns and explicit battle clocks stay independent.
                        if (this.fastAiPlayback && this.isActiveAndEnabled && SkipAiPresentation &&
                            Game.Current.GameState != GameState.GameOver && Game.Current.GetCurrentPlayer()?.IsHuman == false)
                        {
                            if (this.lastHiddenAiFrame == Time.frameCount) return;
                            this.lastHiddenAiFrame = Time.frameCount;
                        }
                        Draw();
                        var ending = this.commandProcessors.OfType<EndTurnProcessor>().FirstOrDefault();
                        if (ending?.HasPendingEliminationPresentation == true && this.GameManager.HasPendingLoad &&
                            this.provider.CommandController.CommandExists(this.LastCommandId + 1) &&
                            this.provider.CommandController.GetCommand(this.LastCommandId + 1) is LoadGameCommand)
                        {
                            ending.CancelPresentation();
                            DoTasks();
                            break;
                        }
                        if (ending?.AdvanceEliminationPresentation() == true)
                            break;
                        if (this.CampaignPresentation != null && this.CampaignPresentation.PresentPendingOffer())
                            break;
                        if (Game.Current.GameState == GameState.GameOver)
                        {
                            PresentCompletedCampaign();
                            if (this.CampaignPresentation != null && this.CampaignPresentation.IsOpen) break;
                            // Discard stale gameplay, but still service a requested load.
                            DoTasks();
                            break;
                        }
                        GenerateAICommands();
                        if (this.activeAiPlan != null) break;
                        RunTickCommands();
                        if (this.commandProcessors.OfType<EndTurnProcessor>().FirstOrDefault()?.HasPendingEliminationPresentation != true)
                            this.CampaignPresentation?.PresentPendingOffer();
                        if (Game.Current.GameState != GameState.GameOver)
                            this.armyManager.CleanupArmies();
                        TryCommitHumanTurnCheckpoint();
                        break;

                    case ExecutionMode.NotStarted:
                    default:
                        // Do nothing
                        break;
                }
            }
        }

        private void GenerateAICommands()
        {
            if (Game.Current.GameState == GameState.GameOver)
                return;
            var currentPlayer = Game.Current.GetCurrentPlayer();
            if (!currentPlayer.IsHuman)
            {
                if (this.InputManager.InputMode != InputMode.AITurn)
                {
                    this.InputManager.SetInputMode(InputMode.AITurn);
                }

                if (!this.provider.CommandController.CommandExists(this.LastCommandId + 1))
                {
                    if (Time.unscaledTime < this.nextAiGenerationTime)
                    {
                        return;
                    }

                    if (this.InteractiveUI && this.isActiveAndEnabled)
                    {
                        // FixedUpdate can run several times before a frame is presented.
                        if (this.lastPlanFrame == Time.frameCount) return;
                        this.lastPlanFrame = Time.frameCount;
                        if (!AdvanceAiPlan()) return;
                    }
                    else
                    {
                        CancelAiPlan();
                        var diagnostics = PlaytestPerformance.Instance;
                        diagnostics?.BeginDecision(this);
                        this.planTimer.Restart();
                        try
                        {
                            if (diagnostics == null) this.adaptaProvider.GenerateCommands();
                            else diagnostics.Measure("ai-decision", this.adaptaProvider.GenerateCommands);
                        }
                        finally
                        {
                            this.planTimer.Stop();
                            diagnostics?.EndDecision(this.adaptaProvider.GetBufferedCommands());
                        }
                    }
                    if (this.planTimer.Elapsed.TotalMilliseconds >= SlowAiGenerationWarningMs)
                    {
                        LogInformation(
                            "AI command generation for {0} took {1:0}ms.",
                            currentPlayer.Clan.ShortName,
                            this.planTimer.Elapsed.TotalMilliseconds);
                    }

                    if (!this.provider.CommandController.CommandExists(this.LastCommandId + 1))
                    {
                        this.nextAiGenerationTime = Time.unscaledTime + AiGenerationRetryDelaySeconds;
                    }
                    else
                    {
                        this.nextAiGenerationTime = 0f;
                    }
                }
            }
        }

        private bool AdvanceAiPlan()
        {
            if (this.activeAiPlan == null)
            {
                this.activeAiPlan = this.adaptaProvider.GenerateCommandSteps();
                this.planTimer.Reset();
                this.planRecorder = PlaytestPerformance.Instance;
                if (this.planRecorder != null)
                {
                    this.planRecorder.BeginSteppedDecision(this);
                    // The checkpoint can itself take a frame. Keep it separate from planning.
                    if (this.planRecorder.Recording) return false;
                }
            }
            var started = this.planTimer.Elapsed.TotalMilliseconds;
            this.planTimer.Start();
            try
            {
                do
                {
                    var more = this.planRecorder == null
                        ? this.activeAiPlan.MoveNext()
                        : this.planRecorder.AdvanceDecision(this.activeAiPlan);
                    if (!more)
                    {
                        this.planTimer.Stop();
                        FinishAiPlan(true);
                        return true;
                    }
                }
                while (this.planTimer.Elapsed.TotalMilliseconds - started < PlanningSliceMs);
                return false;
            }
            finally
            {
                this.planTimer.Stop();
            }
        }

        private void CancelAiPlan() => FinishAiPlan(false);

        private void FinishAiPlan(bool completed)
        {
            var plan = this.activeAiPlan;
            var recorder = this.planRecorder;
            this.activeAiPlan = null;
            this.planRecorder = null;
            plan?.Dispose();
            if (recorder != null)
                recorder.EndSteppedDecision(completed ? this.adaptaProvider.GetBufferedCommands() : null);
        }

        // One shared allowance per tick for AI selection bookkeeping, wherever it runs.
        private const int MaxAiSelectionBookkeepingPerTick = 4;
        private const int MaxHiddenProductionAttemptsPerTick = 8;
        private const int MaxHiddenMoveStepsPerTick = 4;

        /// <summary>
        /// One order with bounded hidden movement or production work. Selection
        /// bookkeeping before and after it shares a single allowance. A bookkeeping
        /// command that does not succeed (failed, rejected or still in progress) ends the
        /// tick's command work: no ordinary DoTasks and no trailing drain. A bookkeeping
        /// command that would exceed the allowance waits for the next tick.
        /// </summary>
        private void RunTickCommands()
        {
            int allowance = MaxAiSelectionBookkeepingPerTick;
            if (!DrainAiSelectionBookkeeping(ref allowance)) return;
            var command = NextAiCommand(out var player);
            bool ordinaryIsBookkeeping = IsAiSelectionBookkeeping(command, player);
            if (ordinaryIsBookkeeping && allowance <= 0) return;
            if (SkipAiPresentation && command is StartProductionCommand start && start.Player == player)
                RunHiddenProductionStarts(start, player);
            else if (SkipAiPresentation && command is MoveOnceCommand move && move.Player == player)
                RunHiddenMove(move, player);
            else
                DoTasks();
            if (ordinaryIsBookkeeping) allowance--;
            DrainAiSelectionBookkeeping(ref allowance);
        }

        // Only advance the same hidden route. Each step still checks occupancy and
        // spends movement normally. Leave arrival and deselection for the next tick.
        private void RunHiddenMove(MoveOnceCommand move, Player player)
        {
            for (int remaining = MaxHiddenMoveStepsPerTick; remaining > 0; remaining--)
            {
                DoTasks();
                if (remaining == 1 || move.Result != ActionState.InProgress ||
                    move.Path == null || move.Path.Count <= 1 || this.IsExecutionHalted ||
                    !SkipAiPresentation || NextAiCommand(out var current) != move || current != player) return;
            }
        }

        // Failed starts have no animation. Execute every order normally so a free unit,
        // delivery or cheaper purchase can still succeed. Yield on the first success.
        private void RunHiddenProductionStarts(StartProductionCommand start, Player player)
        {
            for (int remaining = MaxHiddenProductionAttemptsPerTick; remaining > 0; remaining--)
            {
                DoTasks();
                if (remaining == 1 || this.LastCommandId != start.Id || start.Result != ActionState.Failed ||
                    this.IsExecutionHalted || !SkipAiPresentation) return;

                var next = NextAiCommand(out var current) as StartProductionCommand;
                if (current != player || next == null || next.Player != player) return;
                start = next;
            }
        }

        /// <summary>
        /// Runs front-of-queue unobserved AI selection bookkeeping while the allowance lasts.
        /// Returns false when a drained command did not succeed, so the caller stops.
        /// DoTasks itself still runs exactly one command per call.
        /// </summary>
        private bool DrainAiSelectionBookkeeping(ref int allowance)
        {
            while (allowance > 0 && NextIsAiSelectionBookkeeping())
            {
                int next = this.LastCommandId + 1;
                var command = this.provider.CommandController.GetCommand(next);
                allowance--;
                DoTasks();
                if (this.LastCommandId < next || command.Result != ActionState.Succeeded) return false;
            }

            return true;
        }

        private bool NextIsAiSelectionBookkeeping()
        {
            var command = NextAiCommand(out var player);
            return IsAiSelectionBookkeeping(command, player);
        }

        private Command NextAiCommand(out Player player)
        {
            player = null;
            if (!Game.IsInitialized()) return null;
            var state = Game.Current.GameState;
            if (state != GameState.Ready && state != GameState.SelectedArmy && state != GameState.MovingArmy)
                return null;
            player = Game.Current.GetCurrentPlayer();
            if (player == null || player.IsHuman) return null;
            if (this.InputManager == null || this.InputManager.InputMode != InputMode.AITurn) return null;
            if (this.GameMenu != null && this.GameMenu.IsOpen) return null;
            if (this.CampaignPresentation != null && this.CampaignPresentation.IsOpen) return null;
            int next = this.LastCommandId + 1;
            if (!this.provider.CommandController.CommandExists(next)) return null;
            var command = this.provider.CommandController.GetCommand(next);
            if (state == GameState.MovingArmy && !(command is MoveOnceCommand)) return null;
            return command;
        }

        /// <summary>
        /// Only while AI movement is not followed (Observe off, or no interactive UI): Select
        /// and Deselect then have no visual purpose. Observed AI selection keeps its own ticks,
        /// so the camera and selection reach the army before it moves and stay at its
        /// destination for a tick afterwards.
        /// </summary>
        internal bool IsAiSelectionBookkeeping(ICommandAction command, Player player)
        {
            if (!(command is ArmyCommand armyCommand) || armyCommand.Player != player) return false;
            if (ShouldFollowArmy(player)) return false;
            return command is DeselectArmyCommand || command is SelectArmyCommand;
        }

        private void InitializeSelectedArmyBox()
        {
            var player = Game.Current.GetCurrentPlayer();
            // A valid saved realm can have armies but no remaining capital.
            var startingTile = player.Capitol?.Tile ?? player.GetArmies().FirstOrDefault()?.Tile ?? World.Current.Map[0, 0];
            var worldVector = this.WorldTilemap.ConvertGameToUnityVector(startingTile.X, startingTile.Y);
            this.selectedArmyBox = Instantiate<GameObject>(this.SelectedBoxPrefab, worldVector, Quaternion.identity, this.WorldTilemap.transform).GetComponent<SelectedArmyBox>();
        }

        private void MoveInitialTurnToAiBeforeHumanHandoff()
        {
            if (!this.runAiBeforeInitialHumanTurn)
            {
                return;
            }

            this.runAiBeforeInitialHumanTurn = false;
            if (!Game.IsInitialized() ||
                Game.Current.Players == null ||
                Game.Current.Players.Count < 2)
            {
                return;
            }

            var firstHuman = Game.Current.GetCurrentPlayer();
            if (firstHuman == null || !firstHuman.IsHuman)
            {
                return;
            }

            var firstHumanIndex = Game.Current.Players.IndexOf(firstHuman);
            var firstAiIndex = FindNextAiPlayerIndex(firstHumanIndex);
            if (firstAiIndex < 0)
            {
                return;
            }

            // Turn order is persisted state mutated outside the queue.
            BeginTransitionOutsideQueue();
            SetCurrentPlayerIndex(firstAiIndex);
            this.InputManager.SetInputMode(InputMode.AITurn);
            LogInformation(
                "Initial turn order: running AI turns before handing off to {0}.",
                firstHuman.Clan.DisplayName);
        }

        private void RepaintCityTilesAfterNewGameIfReady()
        {
            if (!this.repaintCityTilesAfterNewGame || !Game.IsInitialized())
            {
                return;
            }

            GetComponent<CityManager>().Reset();
            this.repaintCityTilesAfterNewGame = false;
        }

        private static int FindNextAiPlayerIndex(int startIndex)
        {
            var players = Game.Current.Players;
            for (var offset = 1; offset < players.Count; offset++)
            {
                var index = (startIndex + offset) % players.Count;
                var player = players[index];
                if (player != null && !player.IsHuman && !player.IsDead)
                {
                    return index;
                }
            }

            return -1;
        }

        private static void SetCurrentPlayerIndex(int index)
        {
            var property = typeof(Game).GetProperty(
                "CurrentPlayerIndex",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (property == null)
            {
                throw new InvalidOperationException("Could not update initial turn order.");
            }

            property.SetValue(Game.Current, index);
        }

        internal void Draw()
        {
            if (PlaytestPerformance.Instance == null) DrawSelectedArmiesBox();
            else PlaytestPerformance.Instance.Measure("ui-draw", DrawSelectedArmiesBox);
        }

        /// <summary>
        /// Execute the commands from the UI, AI, or other devices
        /// </summary>
        private void DoTasks()
        {
            ActionState result = ActionState.NotStarted;            
            if (this.IsExecutionHalted) return;

            int nextCommand = this.LastCommandId + 1;
            if (!this.provider.CommandController.CommandExists(nextCommand))
            {
                // Nothing to do
                return;
            }

            // Retrieve next command
            var command = this.provider.CommandController.GetCommand(nextCommand);
            // Every queue step changes persisted state (at least LastCommandId): drop any permit first.
            bool isLoad = command is LoadGameCommand;
            if (!isLoad) BeginQueueTransition();
            if (!command.CanExecuteInCurrentState)
            {
                PlaytestPerformance.Instance?.CommandResult(command, ActionState.Failed, 0, true);
                // Do not invoke a processor: it can have side effects before Execute.
                this.LastCommandId = command.Id;
                return;
            }
            // A load replaces the whole context: it is a rebuild, not an ordinary transition.
            if (isLoad && this.pendingRebuild == null)
            {
                this.pendingRebuild = this.currentEpoch = SaveAuthorization.BeginContextRebuild();
                this.attestedEpoch = null;
            }
            var logCommand = GameLog.InformationEnabled;
            if (logCommand) this.DebugManager.LogInformation($"{command}");
            //LogPlayerKind(command);

            // Execute next command
            foreach (var processor in this.commandProcessors)
            {
                if (processor.CanExecute(command))
                {
                    var recorder = PlaytestPerformance.Instance;
                    var commandTimer = logCommand || recorder?.Recording == true
                        ? System.Diagnostics.Stopwatch.StartNew() : null;
                    this.executingCommand = command;
                    if (PlaytestPerformance.Instance == null) result = processor.Execute(command);
                    else PlaytestPerformance.Instance.Measure(command.GetType().Name, () => result = processor.Execute(command));
                    this.executingCommand = null;
                    if (commandTimer != null)
                    {
                        commandTimer.Stop();
                        recorder?.CommandResult(command, result, commandTimer.Elapsed.TotalMilliseconds);
                        if (logCommand)
                            this.logger.LogInformation("Command duration: " + commandTimer.Elapsed.TotalMilliseconds + "ms");
                    }

                    // Emit snapshot if the command is a game state change
                    EmitSnapshot();
                    break;
                }
            }

            // Process the result
            switch (result)
            {
                case ActionState.Succeeded:
                    this.logger.LogInformation("Task successful");
                    AdvanceCommand(command);
                    break;

                case ActionState.Failed:
                    this.logger.LogInformation("Task failed");
                    AdvanceCommand(command);
                    break;

                case ActionState.InProgress:
                    this.logger.LogInformation("Task started and in progress");
                    // Do not advance command ID
                    break;
            }

            if (result == ActionState.Succeeded || result == ActionState.Failed)
                ObserveCommittedCommand(command, result);
        }

        /// <summary>
        /// Advances the game state based on the specified command.
        /// </summary>
        /// <remarks>If the command is an <see cref="EndTurnCommand"/>, the method transitions the game to
        /// the next player's turn. If the next player is human and the current input mode is set to AI turn, the input
        /// mode is switched to game mode.</remarks>
        /// <param name="command">The command to process, which determines the next game action.</param>
        void AdvanceCommand(Command command)
        {
            this.LastCommandId = command.Id;

            if (command is EndTurnCommand)
            {
                this.InputManager.CompleteEndTurn();
                QueueStartTurnAfterEndTurnIfNeeded();

                var nextPlayer = Game.Current.GetCurrentPlayer();
                if (nextPlayer.IsHuman && this.InputManager.GetInputMode() == InputMode.AITurn)
                {
                    this.InputManager.SetInputMode(InputMode.Game);
                }
            }
        }

        #region Recovery and save authorization

        // A new game owns no load: its rebuild completes once bootstrap begins on the fresh world.
        private void CompleteNewGameRebuildIfReady()
        {
            if (this.pendingRebuild == null || this.IsExecutionHalted || !this.isInitialized ||
                this.AwaitingInitialLoad || this.recoveringFromFault ||
                (this.GameManager != null && this.GameManager.HasPendingLoad))
                return;
            SaveAuthorization.CompleteContextRebuild(this.pendingRebuild);
            this.pendingRebuild = null;
        }

        private void BeginQueueTransition()
        {
            CompleteNewGameRebuildIfReady();
            this.currentEpoch = SaveAuthorization.BeginTransition(this.currentEpoch);
        }

        private void BeginTransitionOutsideQueue()
        {
            if (this.IsExecutionHalted) throw new InvalidOperationException("Execution is halted.");
            BeginQueueTransition();
        }

        private bool TryBeginTransitionOutsideQueue()
        {
            if (this.IsExecutionHalted) return false;
            try
            {
                BeginQueueTransition();
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        private void ObserveCommittedCommand(Command command, ActionState result)
        {
            if (command is LoadGameCommand)
            {
                if (result == ActionState.Succeeded)
                {
                    SaveAuthorization.CompleteContextRebuild(this.pendingRebuild);
                    this.currentEpoch = this.pendingRebuild;
                    this.pendingRebuild = null;
                    this.attestedEpoch = null;
                    this.recoveringFromFault = false;
                    this.humanStartupPending = false;
                    this.restoredTurnPending = true;
                    this.pendingStartupProductionPlayer = null;
                }
                // The setup picker may retry an initial load; the rebuild stays pending meanwhile.
                else if (!this.AwaitingInitialLoad || this.recoveringFromFault)
                {
                    FaultExecution(new InvalidOperationException("The saved game could not be loaded: " +
                        ((LoadGameCommand)command).FailureReason), "LoadGameCommand", command);
                }
                return;
            }

            if (result == ActionState.Succeeded && command is StartTurnCommand startTurn &&
                startTurn.Player != null && startTurn.Player.IsHuman && !startTurn.Player.IsDead)
            {
                this.humanStartupPending = true;
                this.restoredTurnPending = false;
            }
        }

        /// <summary>
        /// True only when every startup step and dialog has committed and the human may give
        /// the next order. An empty queue alone is not sufficient.
        /// </summary>
        internal bool IsAtCommittedHumanIdle(out Player human)
        {
            human = null;
            if (this.IsExecutionHalted || this.ExecutionMode != ExecutionMode.Running || this.AwaitingInitialLoad ||
                this.pendingRebuild != null || !Game.IsInitialized() || this.GameManager.HasPendingLoad)
                return false;
            var state = Game.Current.GameState;
            if (state != GameState.Ready && state != GameState.SelectedArmy) return false;
            var player = Game.Current.GetCurrentPlayer();
            if (player == null || !player.IsHuman || player.IsDead || player.Clan == null) return false;
            // An InProgress command (dialog, announcement, hold) leaves LastCommandId behind the queue.
            if ((this.provider.CommandController.GetLastCommand()?.Id ?? 0) != this.LastCommandId) return false;
            if (this.InputManager == null || this.InputManager.InputMode != InputMode.Game || this.InputManager.EndTurnPending)
                return false;
            if ((this.GameMenu != null && this.GameMenu.IsOpen) ||
                (this.CampaignPresentation != null && this.CampaignPresentation.IsOpen))
                return false;
            if (this.productionPanel != null && this.productionPanel.activeInHierarchy) return false;
            human = player;
            return true;
        }

        // Manual saves only. A finished realm has no new turn-start checkpoint.
        internal RecoverySavePolicy.SavePermit AuthorizeInspectionSave()
        {
            var winner = CompletedWinner();
            if (winner == null || !winner.IsHuman || !ReferenceEquals(this.presentedCompletedGame, Game.Current) ||
                this.IsExecutionHalted || this.ExecutionMode != ExecutionMode.Running || this.AwaitingInitialLoad ||
                this.pendingRebuild != null || this.GameManager.HasPendingLoad || this.executingCommand != null ||
                (this.provider.CommandController.GetLastCommand()?.Id ?? 0) != this.LastCommandId ||
                this.InputManager == null || this.InputManager.EndTurnPending ||
                (this.InputManager.InputMode != InputMode.Game && this.InputManager.InputMode != InputMode.SaveGamePicker) ||
                this.GameMenu?.IsOpen == true || this.CampaignPresentation?.IsOpen == true ||
                (this.productionPanel != null && this.productionPanel.activeInHierarchy))
                throw new InvalidOperationException("A completed human victory must be open for inspection before saving.");

            return SaveAuthorization.AttestCommittedHumanIdle(this.currentEpoch, winner.Clan.ShortName);
        }

        private void TryCommitHumanTurnCheckpoint()
        {
            if (this.IsExecutionHalted) return;
            CompleteNewGameRebuildIfReady();
            if (Game.IsInitialized() && Game.Current.GetCurrentPlayer()?.IsHuman != true)
            {
                // Checkpoints belong to human turns only.
                this.humanStartupPending = false;
                this.restoredTurnPending = false;
                this.pendingStartupProductionPlayer = null;
            }
            if (!IsAtCommittedHumanIdle(out var human)) return;
            if (!ReferenceEquals(this.attestedEpoch, this.currentEpoch))
            {
                SaveAuthorization.AttestCommittedHumanIdle(this.currentEpoch, human.Clan.ShortName);
                this.attestedEpoch = this.currentEpoch;
            }

            // Input stays gated until this attempt finishes: the checkpoint is committed (or visibly
            // failed with the prior autosave bytes retained) before the first player order.
            try
            {
                if (this.restoredTurnPending) PersistanceManager.SuppressRestoredHumanTurn();
                else if (this.humanStartupPending) PersistanceManager.SaveHumanTurnStart(this);
            }
            catch (Exception error) when (IsRecoverableAutosaveFailure(error))
            {
                Debug.LogWarning("Turn-start autosave failed: " + error);
                NotifyUser(this.restoredTurnPending
                    ? "Autosave marker failed. Check disk space and write access; play continues."
                    : "Autosave failed. Check disk space and write access; play continues.");
            }
            // Unexpected exceptions propagate to FixedUpdate and fault; the latch clears both flags.
            this.restoredTurnPending = false;
            this.humanStartupPending = false;
            OpenDeferredStartupProductionPanel();
        }

        private void OpenDeferredStartupProductionPanel()
        {
            var player = this.pendingStartupProductionPlayer;
            this.pendingStartupProductionPlayer = null;
            if (player == null || this.IsExecutionHalted || !Game.IsInitialized()) return;
            if (!ReferenceEquals(Game.Current.GetCurrentPlayer(), player) || !player.IsHuman || player.IsDead ||
                player.Capitol == null)
                return;
            SetProductionMode(ProductionMode.CitySelected);
            ShowProductionManagementPanel(player);
        }

        // Storage-side failures only: AtomicSaveStore replaces bytes after a complete write, so the
        // prior autosave survives these. Everything else is an invariant violation.
        internal static bool IsRecoverableAutosaveFailure(Exception error) =>
            error is System.IO.IOException || error is UnauthorizedAccessException ||
            error is System.IO.InvalidDataException || error is Newtonsoft.Json.JsonException;

        public bool HasCurrentSavePermit()
        {
            if (this.IsExecutionHalted || SaveAuthorization.IsFaulted) return false;
            try
            {
                SaveAuthorization.GetCurrentPermit();
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        /// <summary>
        /// The single fault latch. Stops all queue execution in this context, revokes save
        /// authorization, and shows the recovery panel. Never rethrows and never retries.
        /// </summary>
        internal void FaultExecution(Exception error, string phase, Command command = null)
        {
            if (this.IsExecutionHalted) return;
            this.IsExecutionHalted = true;
            SaveAuthorization.Fault();
            command = command ?? this.executingCommand;
            this.executingCommand = null;
            this.pendingRebuild = null;
            this.attestedEpoch = null;
            this.humanStartupPending = false;
            this.restoredTurnPending = false;
            this.pendingStartupProductionPlayer = null;
            this.FaultDiagnosticId = Guid.NewGuid().ToString("N").Substring(0, 8).ToUpperInvariant();
            var commandText = command == null ? "none" : $"{command.Id}:{command.GetType().Name}";
            this.FaultSummary = $"[{this.FaultDiagnosticId}] {phase}; command {commandText}; " +
                $"{error?.GetType().Name}: {error?.Message}";
            Debug.LogError("WISM execution halted " + this.FaultSummary + Environment.NewLine + error);
            RecoveryStep(() => this.DebugManager?.LogInformation("Execution halted " + this.FaultSummary));
            RecoveryStep(CancelAiPlan);
            RecoveryStep(() => this.commandProcessors?.OfType<StartTurnProcessor>().FirstOrDefault()?.CancelAnnouncement());
            RecoveryStep(() => this.commandProcessors?.OfType<EndTurnProcessor>().FirstOrDefault()?.CancelPresentation());
            RecoveryStep(() => this.commandProcessors?.OfType<HireHeroProcessor>().FirstOrDefault()?.CancelPresentation());
            RecoveryStep(() => this.GameMenu?.ResetForGame());
            RecoveryStep(() => { if (this.SaveLoadPicker != null) this.SaveLoadPicker.Clear(); });
            RecoveryStep(() => this.InputManager?.SetInputMode(InputMode.UI));
            RecoveryStep(() => EnsureRecoveryPanel().Show());
        }

        private static void RecoveryStep(Action step)
        {
            try
            {
                step();
            }
            catch (Exception error)
            {
                Debug.LogWarning("Recovery presentation step failed: " + error.Message);
            }
        }

        internal RecoveryPanel EnsureRecoveryPanel()
        {
            if (this.recoveryPanel == null)
            {
                this.recoveryPanel = GetComponent<RecoveryPanel>();
                if (this.recoveryPanel == null) this.recoveryPanel = gameObject.AddComponent<RecoveryPanel>();
                this.recoveryPanel.Initialize(this);
            }
            return this.recoveryPanel;
        }

        /// <summary>Recovery load from a manual slot (1-based). Never touches the failed queue.</summary>
        public bool RecoverFromSaveSlot(int slot)
        {
            if (slot < 1 || slot > SaveLoadPickerSlotCount) return false;
            var path = System.IO.Path.Combine(PersistanceManager.SaveDirectory, string.Format(RecoverySlotFormat, slot));
            return Recover(() => PersistanceManager.ReadEntities(path, this), "slot " + slot);
        }

        public bool RecoverFromAutosave(bool previous)
        {
            return Recover(() => PersistanceManager.ReadAutosaveEntities(previous, this),
                previous ? "previous checkpoint" : "latest autosave");
        }

        public const int SaveLoadPickerSlotCount = 8;
        private const string RecoverySlotFormat = "WISM{0}.SAV";

        private bool Recover(Func<UnityGameEntity> read, string source)
        {
            try
            {
                // Read and preflight before any global change: a refused load leaves the fault intact.
                this.GameManager.BeginRecoveryLoad(read());
                return true;
            }
            catch (Exception error) when (error is System.IO.IOException || error is System.IO.InvalidDataException ||
                error is UnauthorizedAccessException || error is Newtonsoft.Json.JsonException ||
                error is InvalidOperationException || error is ArgumentException)
            {
                Debug.LogWarning($"Recovery load from {source} failed: {error}");
                RecoveryStep(() => EnsureRecoveryPanel().SetStatus($"Could not load {source}: {error.Message}"));
                return false;
            }
        }

        public void ExitFromRecovery()
        {
            // Exit never saves; the menu's injectable seam keeps tests from quitting the player.
            var exit = this.GameMenu != null ? this.GameMenu.ApplicationExit : null;
            if (exit != null) exit();
            else Application.Quit();
        }

        #endregion

        private void QueueStartTurnAfterEndTurnIfNeeded()
        {
            if (Game.Current.GameState != GameState.StartingTurn ||
                this.provider.CommandController.CommandExists(this.LastCommandId + 1))
            {
                return;
            }

            this.GameManager.StartTurn(Game.Current.GetCurrentPlayer());
        }

        private void LogPlayerKind(Command command)
        {
            var isHuman = Game.Current.GetCurrentPlayer().IsHuman;
            var playerKind = (isHuman) ? "Human" : "AI";
            this.logger.LogInformation($"{playerKind} task executing: {command.Id}: {command.GetType()}");
        }

        private void EmitSnapshot(bool force = false)
        {
            if (force || Time.time >= nextSnapshotTime)
            {
                if (PlaytestPerformance.Instance == null) snapshotBroadcaster.TryEmitSnapshot();
                else PlaytestPerformance.Instance.Measure("map-snapshot", () => snapshotBroadcaster.TryEmitSnapshot());
                nextSnapshotTime = Time.time + snapshotInterval;
            }
        }

        internal void LogInformation(string message, params object[] args)
        {
            if (!GameLog.InformationEnabled) return;
            if (this.DebugManager != null)
            {
                this.DebugManager.LogInformation(message, args);
            }
            else
            {
                Debug.Log(String.Format(message, args));
            }
        }

        internal void SetCameraToSelectedBox()
        {
            if (!ShouldFollowArmy(Game.Current.GetCurrentPlayer()))
            {
                this.cameraFollow.target = null;
                return;
            }
            this.cameraFollow.PanToSelection(this.selectedArmyBox.transform);
        }

        internal void ShowProductionPanel(City city)
        {
            this.productionPanel.GetComponent<CityProduction>()
                            .Initialize(this, city);
            this.productionPanel.SetActive(true);
        }

        internal void ShowCapturedCityProductionPanel(City city, CaptureProductionSelection selection)
        {
            this.productionPanel.GetComponent<CityProduction>()
                            .InitializeCapturedCity(this, city, selection);
            this.productionPanel.SetActive(true);
        }

        internal void FrameBattleAttacker(Army army)
        {
            if (army.Tile == null || !ShouldFollowArmy(army.Player)) return;

            var position = this.WorldTilemap.ConvertGameToUnityVector(army.X, army.Y);
            SetSelectedBoxPosition(position, false);
            this.cameraFollow.PanToSelection(this.selectedArmyBox.transform);
        }

        internal void ShowProductionManagementPanel(Player player)
        {
            if (this.AwaitingTurnCheckpoint && this.executingCommand is RenewProductionCommand)
            {
                // Turn-1 startup request: no production order before the turn-start checkpoint.
                this.pendingStartupProductionPlayer = player;
                return;
            }

            this.productionPanel.GetComponent<CityProduction>()
                            .InitializeManagement(this, player);
            this.productionPanel.SetActive(true);
        }

        internal void ShowProductionManagementPanelForCurrentPlayer()
        {
            var player = Game.Current?.GetCurrentPlayer();
            if (player == null || player.GetCities().Count == 0)
            {
                NotifyUser("No owned cities to manage.");
                return;
            }

            SetProductionMode(ProductionMode.CitySelected);
            ShowProductionManagementPanel(player);
        }

        internal void SelectProductionDestination(City city)
        {
            this.productionPanel.GetComponent<CityProduction>()
                            .SelectDestination(city);
        }

        /// <summary>Shows <paramref name="city"/> in the open production report, if allowed.</summary>
        internal bool TryNavigateProductionReport(City city)
        {
            if (this.productionPanel == null || !this.productionPanel.activeInHierarchy) return false;
            var panel = this.productionPanel.GetComponent<CityProduction>();
            return panel != null && panel.NavigateReportTo(city);
        }

        internal void CancelProductionDestination()
        {
            this.productionPanel.GetComponent<CityProduction>().CancelDestination();
        }

        internal Camera GetMainCamera()
        {
            return this.mainCamera;
        }

        internal void HideSelectedBox()
        {
            this.selectedArmyBox.HideSelectedBox();
        }

        internal void SetSelectedBoxPosition(Vector3 worldVector, bool isActive)
        {
            this.selectedArmyBox.SetActive(isActive);
            this.selectedArmyBox.transform.position = worldVector;
        }

        internal Vector2Int GetSelectedBoxGamePosition()
        {
            return this.worldTilemap.ConvertUnityToGameVector(this.selectedArmyBox.transform.position);
        }

        private const float FastAiInterval = 0.05f;
        private int lastHiddenAiFrame = -1;
        private float standardPlaybackInterval;
        private bool fastAiPlayback;

        internal bool SkipAiPresentation =>
            this.InteractiveUI && !this.ObserveAiMovement && !this.ShowAiCombat;

        private void RefreshAiPlayback()
        {
            // Only update the clock on a presentation
            // transition, and never override an explicit battle interval.
            bool fast = SkipAiPresentation && !this.AwaitingInitialLoad && Game.IsInitialized() &&
                Game.Current.GameState != GameState.GameOver && Game.Current.GetCurrentPlayer()?.IsHuman == false;
            if (fast == this.fastAiPlayback) return;
            this.fastAiPlayback = fast;
            Time.fixedDeltaTime = fast ? FastAiInterval : this.standardPlaybackInterval;
        }

        public void SetTime(float time)
        {
            Time.fixedDeltaTime = time;
            this.fastAiPlayback = false;
            this.standardPlaybackInterval = this.GameManager != null && time == this.GameManager.StandardTime
                ? time : 0f;
            if (this.standardPlaybackInterval > FastAiInterval) RefreshAiPlayback();
        }

        public void SetProductionMode(ProductionMode mode)
        {
            SetCaptureProductionMode(mode, null);
        }

        internal void SetCaptureProductionMode(ProductionMode mode, CaptureProductionSelection selection)
        {
            if (Game.Current.GameState == GameState.SelectedArmy &&
                (selection == null || !selection.CanPreserve()))
            {
                this.inputManager
                    .InputHandler.DeselectObject();
            }

            this.ProductionMode = mode;
        }

        internal void ClearInfoPanel()
        {
            if (!this.InteractiveUI)
            {
                return;
            }

            if (this.inputManager != null && this.inputManager.InputHandler != null)
            {
                this.inputManager.InputHandler.SetCurrentTile(null);
            }

            var messageBoxObject = GameObject.FindGameObjectWithTag("NotificationBox");
            var messageBox = messageBoxObject != null
                ? messageBoxObject.GetComponent<NotificationBox>()
                : null;
            if (messageBox != null)
            {
                messageBox.Notify("");
            }
        }

        public void NotifyUser(string message, params object[] args)
        {
            var formatted = String.Format(message, args);
            if (this.AwaitingInitialLoad) this.GameMenu?.ShowInitialLoadNotice(formatted);
            if (!this.InteractiveUI)
            {
                LogInformation(formatted);
                return;
            }

            var messageBoxObject = GameObject.FindGameObjectWithTag("NotificationBox");
            var messageBox = messageBoxObject != null
                ? messageBoxObject.GetComponent<NotificationBox>()
                : null;
            if (messageBox == null)
            {
                Debug.LogWarning("Cannot notify user because the notification box is unavailable.");
                return;
            }

            messageBox.Notify(formatted);
        }

        internal bool ShouldPresentFor(Player player)
        {
            return this.InteractiveUI && (player?.IsHuman ?? false);
        }

        private void DrawSelectedArmiesBox()
        {
            if (this.selectedArmyBox == null)
            {
                return;
            }

            if (this.InputManager.GetInputMode() != InputMode.Game)
            {
                return;
            }

            this.selectedArmyBox.Draw(this);
        }

        internal void HandleArmyPicker()
        {
            if (Game.Current.GameState == GameState.SelectedArmy)
            {
                var armiesToPick = Game.Current.GetSelectedArmies()[0].Tile.GetAllArmies();
                this.armyPicker.Initialize(this, armiesToPick);
            }
        }

        internal void HandleItemPicker(bool takingItems)
        {
            var mode = (takingItems) ? InputMode.ItemTakePicker : InputMode.ItemDropPicker;
            this.InputManager.SetInputMode(mode);
        }

        internal void HandleSaveLoadPicker(bool saving)
        {
            var mode = (saving) ? InputMode.SaveGamePicker : InputMode.LoadGamePicker;
            this.InputManager.SetInputMode(mode);
        }

        public void HandlePetCompanion()
        {
            if (Game.Current.GameState == GameState.SelectedArmy)
            {
                var selected = Game.Current.GetSelectedArmies();
                var hero = selected.Find(army => army is Hero);
                if (hero != null)
                {
                    NotifyUser(
                        ((Hero)hero).GetCompanionInteraction());
                }
            }
        }

        internal void ToggleMinimap()
        {
            GameObject map = UnityUtilities.GameObjectHardFind("MinimapPanel");
            map.SetActive(!map.activeSelf);
        }

        internal void ToggleHelp()
        {
            GameObject help = UnityUtilities.GameObjectHardFind("HelpText");
            help.SetActive(!help.activeSelf);
        }

        private void SetupCameras()
        {
            this.cameraFollow = UnityUtilities.GameObjectHardFind("MainCamera")
                .GetComponent<CameraFollow>();

            foreach (Camera camera in Camera.allCameras)
            {
                if (camera.name == "MainCamera")
                {
                    this.mainCamera = camera;
                }
                else if (camera.CompareTag("MinimapCamera") || camera.name == "MinimapCamera")
                {
                    this.minimapCamera = camera;
                }
            }

            if (this.mainCamera == null)
            {
                throw new InvalidOperationException("Could not find the MainCamera.");
            }
        }

        private void ConfigureWorldCameras()
        {
            if (!Game.IsInitialized() || World.Current?.Map == null)
            {
                return;
            }

            var mapWidth = World.Current.Map.GetLength(0);
            var mapHeight = World.Current.Map.GetLength(1);
            if (mapWidth <= 0 || mapHeight <= 0)
            {
                return;
            }

            this.cameraFollow?.ConfigureBoundsFromCurrentWorld();

            if (this.minimapCamera == null)
            {
                var minimapObject = GameObject.FindGameObjectWithTag("MinimapCamera");
                if (minimapObject != null)
                {
                    this.minimapCamera = minimapObject.GetComponent<Camera>();
                }
            }

            if (this.minimapCamera == null)
            {
                return;
            }

            this.minimapCamera.orthographic = true;
            ConfigureMinimapGeometry(mapWidth, mapHeight);
            var aspect = this.minimapCamera.targetTexture != null && this.minimapCamera.targetTexture.height > 0
                ? this.minimapCamera.targetTexture.width / (float)this.minimapCamera.targetTexture.height
                : this.minimapCamera.aspect;
            aspect = Mathf.Max(0.01f, aspect);

            this.minimapCamera.orthographicSize = Mathf.Max(mapHeight / 2f, (mapWidth / 2f) / aspect);
            this.minimapCamera.transform.position = new Vector3(
                mapWidth / 2f,
                mapHeight / 2f,
                this.minimapCamera.transform.position.z == 0f ? -10f : this.minimapCamera.transform.position.z);
            ConfigureMinimapCityOverlay();
        }

        private void ConfigureMinimapCityOverlay()
        {
            var map = GameObject.Find("Minimap")?.GetComponent<RectTransform>();
            if (map == null) return;
            var overlay = map.GetComponentInChildren<MinimapCityOverlay>(true);
            if (overlay == null)
            {
                var layer = new GameObject("CityMarkers", typeof(RectTransform), typeof(MinimapCityOverlay));
                layer.transform.SetParent(map, false);
                overlay = layer.GetComponent<MinimapCityOverlay>();
                var rect = overlay.rectTransform;
                rect.anchorMin = Vector2.zero;
                rect.anchorMax = Vector2.one;
                rect.offsetMin = rect.offsetMax = Vector2.zero;
            }
            overlay.transform.SetAsFirstSibling();
            overlay.Bind(World.Current, this.minimapCamera, this.WorldTilemap);
        }

        private void ConfigureMinimapGeometry(int mapWidth, int mapHeight)
        {
            var map = GameObject.Find("Minimap")?.GetComponent<RectTransform>();
            var panel = GameObject.Find("MinimapPanel")?.GetComponent<RectTransform>();
            if (map == null || panel == null) return;

            const float frameBorder = 0.58f;
            float height = map.rect.height > 0f ? map.rect.height : 10.44f;
            float width = height * mapWidth / mapHeight;
            map.anchorMin = map.anchorMax = map.pivot = new Vector2(.5f, .5f);
            map.sizeDelta = new Vector2(width, height);
            map.anchoredPosition = Vector2.zero;
            panel.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width + 2f * frameBorder);
            panel.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height + 2f * frameBorder);
            var collider = panel.GetComponent<BoxCollider2D>();
            if (collider != null)
            {
                collider.size = map.rect.size;
                collider.offset = Vector2.zero;
            }

            // Fit both the UI and camera target. Resizing only the frame would
            // stretch the map; mutating the shared asset would affect other worlds.
            int pixelsPerTile = Mathf.Clamp(1024 / Mathf.Max(mapWidth, mapHeight), 1, 4);
            int textureWidth = mapWidth * pixelsPerTile;
            int textureHeight = mapHeight * pixelsPerTile;
            if (this.ownedMinimapTexture == null || this.ownedMinimapTexture.width != textureWidth ||
                this.ownedMinimapTexture.height != textureHeight)
            {
                if (this.ownedMinimapTexture != null)
                {
                    this.ownedMinimapTexture.Release();
                    Destroy(this.ownedMinimapTexture);
                }
                this.ownedMinimapTexture = new RenderTexture(textureWidth, textureHeight, 24)
                {
                    name = "WorldMinimap", filterMode = FilterMode.Point
                };
                this.ownedMinimapTexture.Create();
            }
            this.minimapCamera.targetTexture = this.ownedMinimapTexture;
            var image = map.GetComponent<UnityEngine.UI.RawImage>();
            if (image != null) image.texture = this.ownedMinimapTexture;
            this.minimapPanel = panel;
            DockMinimapToViewport(panel);
            this.minimapViewport = new Vector2Int(Screen.width, Screen.height);
        }

        private static void DockMinimapToViewport(RectTransform panel)
        {
            Canvas.ForceUpdateCanvases();
            if (!(panel.parent is RectTransform parent) || Screen.width <= 0 || Screen.height <= 0) return;
            // Anchors follow the camera-backed canvas even when its dimensions
            // settle after world startup. Keep the existing pivot/collider origin.
            panel.anchorMin = panel.anchorMax = Vector2.one;
            var margin = new Vector2(4f * parent.rect.width / Screen.width, 4f * parent.rect.height / Screen.height);
            panel.anchoredPosition = -Vector2.Scale(panel.rect.size, Vector2.one - panel.pivot) - margin;
        }

        internal void SetCameraTarget(Transform transform)
        {
            this.cameraFollow.target = Game.IsInitialized() && ShouldFollowArmy(Game.Current.GetCurrentPlayer())
                ? transform : null;
        }

        internal bool ShouldFollowArmy(Player player) => player != null &&
            (player.IsHuman || (this.InteractiveUI && this.ObserveAiMovement));

        internal void SetArmyCameraTarget(Transform target, Player player)
        {
            if (this.GameMenu != null && this.GameMenu.IsOpen) return;
            // Stationary selected armies are drawn as visitors too. Their redraw
            // must not replace the reticle target of an explicit selection pan.
            if (Game.Current.GameState != GameState.MovingArmy) return;
            this.cameraFollow.target = ShouldFollowArmy(player) ? target : null;
        }
    }
}
