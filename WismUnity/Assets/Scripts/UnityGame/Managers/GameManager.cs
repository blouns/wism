using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Wism.Client.Common;
using Wism.Client.Core;
using Wism.Client.Controllers;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Command = Wism.Client.Commands.Command;
using Wism.Client.Modules.Infos;
using Wism.Client.Commands.Armies;
using Wism.Client.Commands.Players;
using Wism.Client.Commands.Cities;
using Wism.Client.Commands.Heros;
using Wism.Client.Data.Entities;
using Wism.Client.Commands.Games;
using Wism.Client.Commands.Locations;
using Wism.Client.Data;
using Assets.Scripts.UnityGame.ModKit;
using Assets.Scripts.Persistance.Entities;

namespace Assets.Scripts.Managers
{
    /// <summary>
    /// The Game Manager is the bridge betweeen Wism.Client and Unity. 
    /// It contains the controller interface for manipulating model.
    /// </summary>
    public class GameManager : MonoBehaviour
    {
        // Game setup defaults
        public const int DefaultRandom = 1990;
        public float StandardTime = 0.25f;
        public float WarTime = 1.0f;
        public const int MaxArmies = Army.MaxArmies;
        public readonly static string DefaultWorld = @"Illuria";
        public readonly static string DefaultModPath = UnityModKitSelection.PluginModRoot;
        public readonly static string DefaultWorldModPath = System.IO.Path.Combine(DefaultModPath, ModFactory.WorldsPath, DefaultWorld);

        [SerializeField]
        private string worldName = DefaultWorld;
        [SerializeField]
        private string modPath = DefaultModPath;

        // Controllers for the WISM Client API
        private ControllerProvider provider;
        private CommandController commandController;
        private UnityManager unityManager;
        private readonly Dictionary<LoadGameCommand, PendingLoad> pendingLoads = new Dictionary<LoadGameCommand, PendingLoad>();

        internal bool HasPendingLoad => this.pendingLoads.Count > 0;

        public ControllerProvider ControllerProvider { get => this.provider; set => this.provider = value; }
        public IWismLoggerFactory LoggerFactory { get; set; }

        public string WorldName { get => this.worldName; set => this.worldName = value; }
        public string ModPath { get => this.modPath; set => this.modPath = value; }

        public void Initialize()
        {
            // WISM API Command Controller setup
            this.LoggerFactory = new WismLoggerFactory();
            var repo = new WismClientInMemoryRepository(new SortedList<int, Command>());
            this.provider = new ControllerProvider()
            {
                ArmyController = new ArmyController(this.LoggerFactory),
                CityController = new CityController(this.LoggerFactory),
                CommandController = new CommandController(this.LoggerFactory, repo),
                GameController = new GameController(this.LoggerFactory),
                LocationController = new LocationController(this.LoggerFactory),
                HeroController = new HeroController(this.LoggerFactory),
                PlayerController = new PlayerController(this.LoggerFactory)
            };
            this.commandController = this.provider.CommandController;
        }

        public void SelectArmies(List<Army> armies)
        {
            if (armies is null)
            {
                throw new System.ArgumentNullException(nameof(armies));
            }

            var selectedArmies = Game.Current.GetSelectedArmies();
            if (selectedArmies != null &&
                selectedArmies.Count > 0 &&
                !AreSameArmies(selectedArmies, armies))
            {
                this.commandController.AddCommand(
                    new DeselectArmyCommand(this.provider.ArmyController, selectedArmies));
            }

            this.commandController.AddCommand(
                new SelectArmyCommand(this.provider.ArmyController, armies));
        }

        private static bool AreSameArmies(List<Army> first, List<Army> second)
        {
            return first.Count == second.Count &&
                   !first.Except(second).Any();
        }

        public void DeselectArmies()
        {
            var selectedArmies = Game.Current.GetSelectedArmies();
            if (selectedArmies == null || selectedArmies.Count == 0)
            {
                return;
            }

            this.commandController.AddCommand(
                new DeselectArmyCommand(this.provider.ArmyController, selectedArmies));
        }

        public void ConscriptArmies(Player player, Tile tile, List<ArmyInfo> armyKinds)
        {
            this.commandController.AddCommand(
                new ConscriptArmiesCommand(this.provider.PlayerController, player, tile, armyKinds));
        }

        public void PrepareForBattle(int x, int y)
        {
            this.commandController.AddCommand(
                new PrepareForBattleCommand(this.provider.ArmyController, Game.Current.GetSelectedArmies(), x, y));
        }

        /// <summary>
        /// Attack the target with currently selected armies.
        /// </summary>
        /// <param name="x">X coordinate to attack</param>
        /// <param name="y">Y coordinate to attack</param>
        /// <remarks>
        /// Attacking is comprised of three commands:
        ///   1. Prepare
        ///   2. Attack
        ///   3. Complete
        /// </remarks>
        public void AttackWithSelectedArmies(int x, int y)
        {
            PrepareForBattle(x, y);

            var attackCommand = new AttackOnceCommand(this.provider.ArmyController, Game.Current.GetSelectedArmies(), x, y);
            this.commandController.AddCommand(attackCommand);

            this.commandController.AddCommand(
                new CompleteBattleCommand(this.provider.ArmyController, attackCommand));
        }

        public void MoveSelectedArmies(int x, int y)
        {
            this.commandController.AddCommand(
                new MoveOnceCommand(this.provider.ArmyController, Game.Current.GetSelectedArmies(), x, y));
        }

        public void DefendSelectedArmies()
        {
            if (!Game.Current.ArmiesSelected()) return;
            this.commandController.AddCommand(
                new DefendCommand(this.provider.ArmyController, Game.Current.GetSelectedArmies()));
            this.commandController.AddCommand(new SelectNextArmyCommand(this.provider.ArmyController));
        }

        public void QuitSelectedArmies()
        {
            this.commandController.AddCommand(
                new QuitArmyCommand(this.provider.ArmyController, Game.Current.GetSelectedArmies()));
        }

        public void SelectNextArmy()
        {
            this.commandController.AddCommand(
                new Assets.Scripts.CommandProcessors.SelectNextArmyFromInputCommand(this.provider.ArmyController));
        }

        public void StartProduction(City productionCity, ArmyInfo armyKind, City destinationCity = null)
        {
            this.commandController.AddCommand(
                new StartProductionCommand(this.provider.CityController, productionCity, armyKind, destinationCity));
        }

        public void StopProduction(City productionCity)
        {
            this.commandController.AddCommand(
                new StopProductionCommand(this.provider.CityController, productionCity));
        }

        public void StartTurn()
        {
            StartTurn(Game.Current.GetNextPlayer());
        }

        /// <summary>
        /// Start the given player's turn
        /// </summary>
        /// <param name="player">Player whose turn it is</param>
        /// <remarks>
        /// Starting a turn is comprised of:
        ///  1. Start turn
        ///  2. Recruit new heros
        ///  3. Hire new heros
        ///  4. Renew production
        /// </remarks>
        public void StartTurn(Player player)
        {
            this.commandController.AddCommand(
                new StartTurnCommand(this.provider.GameController, player));

            // Check for and hire any new heros
            var recruitHeroCommand = new RecruitHeroCommand(this.provider.PlayerController, player);
            this.commandController.AddCommand(
                recruitHeroCommand);
            this.commandController.AddCommand(
                new HireHeroCommand(this.provider.PlayerController, recruitHeroCommand));

            // Renew production
            var reviewProductionCommand = new ReviewProductionCommand(this.provider.CityController, player);
            this.commandController.AddCommand(
                reviewProductionCommand);
            this.commandController.AddCommand(
                new RenewProductionCommand(this.provider.CityController, player, reviewProductionCommand));
        }

        public void EndTurn()
        {
            if (!GetUnityManager().InputManager.TryBeginEndTurn()) return;
            this.commandController.AddCommand(
                new EndTurnCommand(this.provider.GameController, Game.Current.GetCurrentPlayer()));
        }

        public void SearchLocation()
        {
            if (!Game.Current.ArmiesSelected())
            {
                return;
            }

            var armies = Game.Current.GetSelectedArmies();
            var location = armies[0].Tile.Location;
            if (location == null)
            {
                // TODO: Perhaps say "you found nothing"?
                Debug.Log("No location on this tile.");
                return;
            }

            var unavailableReason = RuinsSearchEligibility.UnavailableReason(armies, location);
            if (unavailableReason != null)
            {
                NotifyUser(unavailableReason);
                return;
            }

            Command command;
            switch (location.Kind)
            {
                case "Library":
                    command = new SearchLibraryCommand(this.provider.LocationController, armies, location);
                    break;
                case "Ruins":
                case "Tomb":
                    command = new SearchRuinsCommand(this.provider.LocationController, armies, location);
                    break;
                case "Sage":
                    command = new SearchSageCommand(this.provider.LocationController, armies, location);
                    break;
                case "Temple":
                    command = new SearchTempleCommand(this.provider.LocationController, armies, location);
                    break;
                default:
                    throw new InvalidOperationException("No location to search.");
            }
            this.commandController.AddCommand(command);
        }

        internal void Build()
        {
            if (!GetUnityManager().InputManager.CanAcceptGameplayInput) return;
            if (!Game.Current.ArmiesSelected())
            {
                NotifyUser("You must have an army selected to build.");
                return;
            }

            var armies = Game.Current.GetSelectedArmies();
            var city = armies[0].Tile.City;
            if (city == null)
            {
                this.commandController.AddCommand(new BuildTowerCommand(armies, armies[0].Tile));
                return;
            }

            this.commandController.AddCommand(
                new BuildCityCommand(this.provider.CityController, city));
        }

        internal void RazeCity()
        {
            if (!GetUnityManager().InputManager.CanAcceptGameplayInput) return;
            if (!Game.Current.ArmiesSelected())
            {
                return;
            }

            var armies = Game.Current.GetSelectedArmies();
            var selectedTile = armies[0].Tile;
            var city = selectedTile.City;
            if (city == null)
            {
                if (selectedTile.IsTower())
                {
                    this.commandController.AddCommand(
                        new RazeTowerCommand(armies, selectedTile));
                    return;
                }

                NotifyUser("Only cities and towers can be razed.");
                return;
            }

            this.commandController.AddCommand(
                new RazeCityCommand(this.provider.CityController, city));
        }

        public void TakeItems(Hero hero, List<Artifact> items)
        {
            this.commandController.AddCommand(
                new TakeItemsCommand(this.provider.HeroController, hero, items));
        }

        public void DropItems(Hero hero, List<Artifact> items)
        {
            this.commandController.AddCommand(
                new DropItemsCommand(this.provider.HeroController, hero, items));
        }

        public void NewGame(GameEntity settings)
        {
            var unityGame = UnityUtilities.GameObjectHardFind("UnityManager")
                .GetComponent<UnityManager>();

            this.commandController.AddCommand(
                new NewGameCommand(this.provider.GameController, settings));

            // TODO: Clear the persistence snapshots?
        }

        internal void LoadGame(string filename)
        {
            if (HasPendingLoad) throw new System.IO.InvalidDataException("Another saved game is still loading.");
            var unityGame = UnityUtilities.GameObjectHardFind("UnityManager")
                .GetComponent<UnityManager>();
            var snapshot = PersistanceManager.ReadEntities(filename, unityGame);
            LoadPreparedGame(snapshot);
        }

        internal void LoadPreparedGame(UnityGameEntity snapshot)
            => QueueSnapshot(snapshot, enteringScene: false);

        internal void LoadTransferredGame(UnityGameEntity snapshot)
            => QueueSnapshot(snapshot, enteringScene: true);

        // The same scene can host different terrain sheets. Returning to a scene-authored
        // map also needs its original tiles back, including cells painted by the last pack.
        internal static bool SameMapContent(string currentRoot, string currentWorld, IEnumerable<string> currentPacks,
            string savedRoot, string savedWorld, IEnumerable<string> savedPacks)
        {
            return string.Equals(currentRoot?.Replace('\\', '/'), savedRoot?.Replace('\\', '/'), StringComparison.Ordinal)
                && string.Equals(currentWorld, savedWorld, StringComparison.Ordinal)
                && (currentPacks ?? Array.Empty<string>()).SequenceEqual(savedPacks ?? Array.Empty<string>(), StringComparer.Ordinal);
        }

        private void QueueSnapshot(UnityGameEntity snapshot, bool enteringScene)
        {
            if (HasPendingLoad) throw new System.IO.InvalidDataException("Another saved game is still loading.");
            var unityGame = UnityUtilities.GameObjectHardFind("UnityManager")
                .GetComponent<UnityManager>();
            // Every refusal happens here, before any mod, world, game, settings or scene mutation.
            var savedScene = PreflightLoadSnapshot(snapshot, out var savedWorld, out var savedSelection, out var loadSelection, out var savedRoot);
            var sceneName = System.IO.Path.GetFileNameWithoutExtension(savedScene);
            var sameScene = string.Equals(UnityEngine.SceneManagement.SceneManager.GetActiveScene().name,
                sceneName, StringComparison.OrdinalIgnoreCase);
            // A transferred snapshot has a fresh scene and no prior map to compare.
            if (!sameScene || (!enteringScene && !SameMapContent(this.ModPath, this.WorldName,
                ModFactory.ActiveFeaturePackIds, savedRoot, savedWorld, loadSelection?.PackIds)))
            {
                var preparation = new PendingLoad(this, snapshot);
                try
                {
                    try
                    {
                        if (savedSelection == null) ApplyLegacySaveModContext(unityGame, snapshot);
                        else UnityModKitSelection.ApplySavedSelection(unityGame, loadSelection, null);
                        // Reconstruction uses the active terrain and clan catalogs.
                        MapBuilder.Initialize();
                        Wism.Client.Factories.GameFactory.ValidateLoad(snapshot.WismGameEntity);
                    }
                    finally
                    {
                        preparation.Restore(this);
                        MapBuilder.Initialize();
                    }
                }
                catch (Exception error)
                {
                    throw new LoadMutationFailedException("The saved campaign could not be reconstructed.", error);
                }

                // Carry the checked snapshot, not a filename that may change during transition.
                UnityManager.SetNewGameSettings(new Assets.Scripts.UnityGame.Persistance.Entities.UnityNewGameEntity
                {
                    IsNewGame = false, InteractiveUI = true, WorldName = savedWorld, PreparedLoadSnapshot = snapshot
                });
                UnityEngine.SceneManagement.SceneManager.LoadScene(savedScene);
                return;
            }
            var pending = new PendingLoad(this, snapshot);
            var command = new LoadGameCommand(this.provider.GameController, snapshot.WismGameEntity);
            try
            {
                if (savedSelection == null) ApplyLegacySaveModContext(unityGame, snapshot);
                else UnityModKitSelection.ApplySavedSelection(unityGame, loadSelection, null);
                if (enteringScene)
                {
                    MapBuilder.Initialize();
                    UnityPresentationSprites.EnsureLoaded();
                    unityGame.WorldTilemap.PaintSavedWorld(this.ModPath, this.WorldName);
                }
                this.pendingLoads.Add(command, pending);
                this.commandController.AddCommand(command);
            }
            catch (Exception error)
            {
                this.pendingLoads.Remove(command);
                pending.Restore(this);
                throw new LoadMutationFailedException("The saved game's mod selection could not be applied.", error);
            }
        }

        /// <summary>
        /// A load failed after mod, world or game globals were changed. The prior game may be only
        /// partially restored, so callers outside initial setup must halt rather than keep playing.
        /// Errors before mutation (read and preflight) are plain IO, data or compatibility exceptions.
        /// Deliberately not an IO/data exception, so generic safe-refusal catches never absorb it.
        /// </summary>
        internal sealed class LoadMutationFailedException : Exception
        {
            internal LoadMutationFailedException(string message, Exception inner) : base(message, inner) { }
        }

        /// <summary>
        /// Read-only load preflight shared by normal and recovery loads. Changes no mod, world, game,
        /// persistence or Unity global. Returns the build scene (as resolved by UnityWorldSceneCatalog)
        /// that must host the save. Throws SaveCompatibilityException or InvalidDataException to refuse.
        /// </summary>
        internal static string PreflightLoadSnapshot(UnityGameEntity snapshot)
        {
            return PreflightLoadSnapshot(snapshot, out _, out _, out _, out _);
        }

        private static string PreflightLoadSnapshot(UnityGameEntity snapshot, out string savedWorld,
            out ModKitSelectionEntity savedSelection, out ModKitSelectionEntity loadSelection, out string savedRoot)
        {
            if (snapshot?.WismGameEntity?.World == null || snapshot.CameraPosition == null ||
                snapshot.CameraPosition.Length != 3 ||
                Array.Exists(snapshot.CameraPosition, value => float.IsNaN(value) || float.IsInfinity(value)))
                throw new System.IO.InvalidDataException("The saved game is incomplete or has invalid camera data.");
            // The core world name is required; an absent envelope name falls back to it, a conflicting one is refused.
            savedWorld = SavedWorldIdentity.Resolve(snapshot.WorldName, snapshot.WismGameEntity.World.Name);
            savedSelection = snapshot.ModKitSelection ?? snapshot.WismGameEntity.ModKitSelection;
            loadSelection = savedSelection;
            if (savedSelection == null && !System.IO.Directory.Exists(UnityModKitSelection.PluginModRoot))
                throw new Wism.Client.Data.SaveCompatibilityException(
                    "This older save needs the original bundled content. Open it with its matching version. Your save is unchanged.");
            if (!SupportedSaveCompatibility.SelectionsAgree(snapshot.ModKitSelection, snapshot.WismGameEntity.ModKitSelection) ||
                (savedSelection != null && !string.Equals(savedSelection.World, savedWorld, StringComparison.Ordinal)))
                throw new Wism.Client.Data.SaveCompatibilityException("The saved game's content selections disagree.");
            savedRoot = UnityModKitSelection.ResolveSavedModRoot(savedSelection);
            if (savedSelection != null)
            {
                if (savedSelection.ModRootId == UnityModKitSelection.ClassicId)
                {
                    try { ClassicArtwork.Verify(savedRoot); }
                    catch (Exception error) when (error is System.IO.IOException || error is System.IO.InvalidDataException ||
                        error is UnauthorizedAccessException)
                    {
                        throw new Wism.Client.Data.SaveCompatibilityException(
                            "Classic artwork is missing or changed. Verify and import again. Your save is unchanged.");
                    }
                }
                var compatibility = Wism.Client.Modules.Profiles.ModKitSelectionService.VerifySavedSelection(
                    savedRoot, savedSelection, UnityModKitSelection.ResolveWismVersion());
                if (!compatibility.IsLoadable)
                {
                    if (!SupportedSaveCompatibility.CanLoadKnownIlluriaRevision(
                        compatibility, savedSelection, snapshot.WismGameEntity.World))
                        throw new Wism.Client.Data.SaveCompatibilityException(
                            compatibility.Issues.FirstOrDefault(issue => issue.Code == "save-file-changed")?.Message ??
                            "This save requires different world or mod content. Restore the matching content before loading; the save has not been changed.");
                    // Apply the verified installed context without rewriting the snapshot's provenance or coordinates.
                    loadSelection = compatibility.Selection;
                }
            }
            Wism.Client.Factories.GameFactory.ValidateSnapshotData(snapshot.WismGameEntity, savedRoot);
            SupportedSaveCompatibility.ValidateSiteLinks(snapshot.WismGameEntity.World);
            var explicitScene = savedSelection == null ? null : UnityModKitSelection.Inspect(
                savedSelection.ProfileId, savedSelection.PackIds, savedSelection.World, savedRoot).unityScene;
            var savedScene = UnityWorldSceneCatalog.Resolve(savedWorld, explicitScene);
            if (savedScene == null)
                throw new Wism.Client.Data.SaveCompatibilityException(
                    $"This build lacks the scene for {savedWorld}. Use a build with that world or choose another save.");
            return savedScene;
        }

        internal void CompletePendingLoad(LoadGameCommand command, ActionState result)
        {
            if (!this.pendingLoads.TryGetValue(command, out var pending)) return;
            this.pendingLoads.Remove(command);
            if (result == ActionState.Succeeded)
            {
                try
                {
                    AlignLocationMarkersToWorld();
                }
                catch (Exception error)
                {
                    // Core state is already replaced: deny saves and let the execution owner fault.
                    PersistanceManager.SaveAuthorization.Fault();
                    throw new InvalidOperationException(
                        "The loaded world's site markers could not be aligned. Saving is disabled until the game is recovered.", error);
                }
                PersistanceManager.SetLastSnapshot(pending.Snapshot);
            }
            else pending.Restore(this);
        }

        private void AlignLocationMarkersToWorld()
        {
            var container = UnityUtilities.GameObjectHardFind("Locations");
            var alignment = container.GetComponent<Assets.Scripts.UnityGame.Persistance.LoadedLocationMarkers>();
            if (alignment == null)
                alignment = container.AddComponent<Assets.Scripts.UnityGame.Persistance.LoadedLocationMarkers>();
            var tilemap = GetUnityManager().WorldTilemap;
            alignment.Align(World.Current.GetLocations().Select(site => new LocationEntity
            {
                LocationShortName = site.ShortName, X = site.X, Y = site.Y
            }).ToArray(), (x, y) => tilemap.ConvertGameToUnityVector(x, y),
                position => tilemap.ConvertUnityToGameVector(position));
        }

        private sealed class PendingLoad
        {
            internal readonly UnityGameEntity Snapshot;
            private readonly string modPath = ModFactory.ModPath;
            private readonly string worldPath = ModFactory.WorldPath;
            private readonly List<string> packs = ModFactory.ActiveFeaturePackIds.ToList();
            private readonly UnityModKitSelectionReport report = UnityModKitRuntimeSelection.LastReport;
            private readonly string managerModPath;
            private readonly string managerWorldName;

            internal PendingLoad(GameManager manager, UnityGameEntity snapshot)
            {
                Snapshot = snapshot;
                this.managerModPath = manager.ModPath;
                this.managerWorldName = manager.WorldName;
            }

            internal void Restore(GameManager manager)
            {
                ModFactory.ModPath = this.modPath;
                ModFactory.WorldPath = this.worldPath;
                ModFactory.ActiveFeaturePackIds = this.packs;
                ModFactory.ResetCache();
                UnityModKitRuntimeSelection.Set(this.report);
                manager.ModPath = this.managerModPath;
                manager.WorldName = this.managerWorldName;
            }
        }

        private static void ApplyLegacySaveModContext(UnityManager unityGame, UnityGameEntity snapshot)
        {
            var worldName = snapshot.WismGameEntity?.World?.Name;
            if (string.IsNullOrWhiteSpace(worldName))
            {
                worldName = string.IsNullOrWhiteSpace(snapshot.WorldName)
                    ? DefaultWorld
                    : snapshot.WorldName;
            }

            ModFactory.ModPath = DefaultModPath;
            ModFactory.WorldPath = worldName;
            ModFactory.ActiveFeaturePackIds = new List<string>();
            ModFactory.ResetCache();
            UnityModKitRuntimeSelection.Clear();

            if (unityGame != null && unityGame.GameManager != null)
            {
                unityGame.GameManager.ModPath = DefaultModPath;
                unityGame.GameManager.WorldName = worldName;
            }

            Debug.Log($"Applied legacy save mod context: {DefaultModPath}, world '{worldName}'.");
        }

        internal void SaveGame(string filename, string saveGameName)
        {
            var unityGame = UnityUtilities.GameObjectHardFind("UnityManager")
                .GetComponent<UnityManager>();
            if (unityGame.IsExecutionHalted)
                throw new InvalidOperationException("Saving is disabled while execution is halted.");
            PersistanceManager.Save(filename, saveGameName, unityGame);
        }

        /// <summary>
        /// Recovery from a halted context. Always reloads the scene, even when it is the active one,
        /// so the restored game gets fresh managers and an empty command queue.
        /// </summary>
        internal void BeginRecoveryLoad(UnityGameEntity snapshot)
        {
            var unityGame = GetUnityManager();
            if (!unityGame.IsExecutionHalted)
                throw new InvalidOperationException("Recovery load is only available after execution halts.");
            var savedScene = PreflightLoadSnapshot(snapshot);
            UnityManager.SetNewGameSettings(new Assets.Scripts.UnityGame.Persistance.Entities.UnityNewGameEntity
            {
                IsNewGame = false,
                InteractiveUI = unityGame.InteractiveUI,
                WorldName = SavedWorldIdentity.Resolve(snapshot.WorldName, snapshot.WismGameEntity.World.Name),
                PreparedLoadSnapshot = snapshot
            });
            UnityEngine.SceneManagement.SceneManager.LoadScene(savedScene);
        }

        private void NotifyUser(string message, params object[] args)
        {
            GetUnityManager().NotifyUser(message, args);
        }

        private UnityManager GetUnityManager()
        {
            if (this.unityManager == null)
            {
                this.unityManager = UnityUtilities.GameObjectHardFind("UnityManager")
                    .GetComponent<UnityManager>();
            }

            return this.unityManager;
        }
    }
}
