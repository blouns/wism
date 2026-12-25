using Assets.Scripts.Managers;
using Assets.Scripts.UnityGame.Factories;
using Assets.Scripts.UnityGame.ModKit;
using Assets.Scripts.UnityGame.Persistance.Entities;
using System;
using System.Reflection;
using UnityEngine;
using Wism.Client.Core;
using Wism.Client.Core.Armies;
using Wism.Client.Core.Armies.TerrainTraversalStrategies;
using Wism.Client.Core.Armies.WarStrategies;
using Wism.Client.Data.Entities;
using Wism.Client.Pathing;

namespace Assets.Scripts
{
    public class UnityGameFactory : MonoBehaviour
    {
        private UnityManager unityManager;
        private DebugManager debugManager;
        private bool isInitialized;

        private string worldName = GameManager.DefaultWorld;
        private string modPath = GameManager.DefaultModPath;
        public string WorldName { get => this.worldName; set => this.worldName = value; }
        public string ModPath { get => this.modPath; set => this.modPath = value; }

        public void Start()
        {
            Initialize();
        }

        private void Initialize()
        {
            if (!this.isInitialized)
            {
                this.unityManager = UnityUtilities.GameObjectHardFind("UnityManager")
                    .GetComponent<UnityManager>();
                this.debugManager = this.unityManager
                    .GetComponent<DebugManager>();

                // Factory uses world name to load ModFactory data (mod path)
                if (this.unityManager == null || !this.unityManager.IsInitalized())
                {
                    this.WorldName = GameManager.DefaultWorld;
                    this.ModPath = GameManager.DefaultModPath;
                }
                else
                {
                    this.WorldName = this.unityManager.GameManager.WorldName;
                    this.ModPath = this.unityManager.GameManager.ModPath;
                }

                this.isInitialized = true;
            }
        }

        public void CreateGame(UnityNewGameEntity newGameEntity)
        {
            if (newGameEntity is null)
            {
                throw new ArgumentNullException(nameof(newGameEntity));
            }

            ValidateNewGameSettings(newGameEntity);

            Initialize();
            this.debugManager = this.debugManager = UnityUtilities.GameObjectHardFind("UnityManager")
                    .GetComponent<DebugManager>();
            this.unityManager.InteractiveUI = newGameEntity.InteractiveUI;
            this.unityManager.ShowAiCombat = newGameEntity.ShowAiCombat;
            this.unityManager.SoundEnabled = newGameEntity.SoundEnabled;
            this.unityManager.RestorePendingPlayerControls(null);
            this.unityManager.ObserveAiMovement = newGameEntity.ObserveAiMovement;

            if (newGameEntity.ModKitSelection != null)
            {
                var report = UnityModKitSelection.Apply(
                    this.unityManager,
                    newGameEntity.ModKitSelection.ProfileId,
                    newGameEntity.ModKitSelection.PackIds,
                    newGameEntity.ModKitSelection.World,
                    UnityModKitSelection.ResolveSavedModRoot(newGameEntity.ModKitSelection));
                if (!report.isGreen)
                {
                    throw new InvalidOperationException(report.outcome);
                }
            }
            else
            {
                // Scene-authored legacy paths are editor conveniences, not the
                // packaged mod root validated by GameSetup.
                UnityModKitSelection.Apply(this.unityManager, null, Array.Empty<string>(),
                    newGameEntity.WorldName, UnityModKitSelection.PluginModRoot);
            }

            // Set up the Game
            this.WorldName = newGameEntity.WorldName;
            this.debugManager.LogInformation($"Creating new game in { this.WorldName }...");

            // Game settings
            this.debugManager.LogInformation("Creating new game settings...");
            GameEntity settings = new GameEntity();
            settings.Random = new RandomEntity() { Seed = ResolveRandomSeed(newGameEntity.RandomSeed) };
            settings.WarStrategy = CreateDefaultWarStrategy();
            settings.MovementStrategies = CreateDefaultMovementStrategies();
            settings.TraversalStrategies = CreateDefaultTraversalStrategies();
            settings.PathingStrategy = CreateDefaultPathingStrategy();
            settings.ModKitSelection = newGameEntity.ModKitSelection;

            // TODO: Random start location setting

            // Ready players
            this.debugManager.LogInformation($"Creating { newGameEntity.Players.Length } players...");
            var playerFactory = new UnityPlayerFactory();
            settings.Players = playerFactory.CreatePlayers(newGameEntity.Players);

            this.debugManager.LogInformation("Creating world from scene " + this.WorldName + "...");
            UnityWorldFactory worldFactory = new UnityWorldFactory(this.debugManager);
            settings.World = worldFactory.CreateWorld(this.WorldName, this.unityManager);

            this.debugManager.LogInformation("Initializing game...");
            this.unityManager.GameManager.NewGame(settings);
        }

        private static int ResolveRandomSeed(int requestedSeed)
        {
            if (requestedSeed > 0)
            {
                return requestedSeed;
            }

            var generatedSeed = Guid.NewGuid().GetHashCode();
            return generatedSeed == int.MinValue
                ? int.MaxValue
                : Math.Abs(generatedSeed);
        }

        private AssemblyEntity CreateDefaultPathingStrategy()
        {           
            var entity = new AssemblyEntity()
            {
                AssemblyName = Assembly.GetAssembly(typeof(AStarPathingStrategy)).FullName,
                TypeName = (typeof(AStarPathingStrategy)).FullName
            };

            return entity;
        }

        public void LoadNewGame()
        {
            Initialize();
            this.debugManager = this.debugManager = UnityUtilities.GameObjectHardFind("UnityManager")
                    .GetComponent<DebugManager>();

            // A cold load has no prior map or mod cache. Prepare the selected content
            // for the picker without treating it as the requested save's identity.
            var selection = UnityModKitRuntimeSelection.CurrentSelection;
            if (!string.IsNullOrWhiteSpace(selection?.ModRootId))
            {
                UnityModKitSelection.ApplySavedSelection(this.unityManager, selection, null);
                this.WorldName = selection.World;
                this.ModPath = Wism.Client.Modules.ModFactory.ModPath;
                Game.CreateDefaultGame(selection.World);
                this.unityManager.WorldTilemap.CreateWorldFromScene();
            }
            else
            {
                Game.CreateDefaultGame();
                World.CreateDefaultWorld();
            }

            // UnityManager opens the picker after every component has run Start.
        }

        private static void ValidateNewGameSettings(UnityNewGameEntity newGameEntity)
        {
            if (!newGameEntity.IsNewGame)
            {
                throw new ArgumentException("Settings are not valid for a new game", nameof(newGameEntity));
            }
        }

        private static AssemblyEntity CreateDefaultWarStrategy()
        {
            var entity = new AssemblyEntity()
            {
                AssemblyName = Assembly.GetAssembly(typeof(DefaultWarStrategy)).FullName,
                TypeName = (typeof(DefaultWarStrategy)).FullName
            };

            return entity;
        }

        private static AssemblyEntity[] CreateDefaultTraversalStrategies()
        {
            var composite = CompositeTraversalStrategy.CreateDefault();

            var strategyEntities = new AssemblyEntity[composite.Strategies.Count];
            for (int i = 0; i < strategyEntities.Length; i++)
            {
                strategyEntities[i] = new AssemblyEntity()
                {
                    AssemblyName = Assembly.GetAssembly(composite.Strategies[i].GetType()).FullName,
                    TypeName = composite.Strategies[i].GetType().FullName
                };
            }

            return strategyEntities;
        }

        private static AssemblyEntity[] CreateDefaultMovementStrategies()
        {
            var coordinator = MovementStrategyCoordinator.CreateDefault();

            var strategyEntities = new AssemblyEntity[coordinator.Strategies.Count];
            for (int i = 0; i < strategyEntities.Length; i++)
            {
                strategyEntities[i] = new AssemblyEntity()
                {
                    AssemblyName = Assembly.GetAssembly(coordinator.Strategies[i].GetType()).FullName,
                    TypeName = coordinator.Strategies[i].GetType().FullName
                };
            }

            return strategyEntities;
        }

        public static UnityNewGameEntity CreateDefaultGameSettings()
        {
            var settings = new UnityNewGameEntity();

            settings.WorldName = GameManager.DefaultWorld;
            settings.InteractiveUI = true;
            settings.RandomStartLocations = false;
            settings.RandomSeed = 0;
            settings.IsNewGame = true;
            CreateDefaultPlayers(settings);

            return settings;
        }

        private static void CreateDefaultPlayers(UnityNewGameEntity settings)
        {
            settings.Players = new UnityPlayerEntity[]
            {
                new UnityPlayerEntity()
                {
                    ClanName = "Sirians",
                    IsHuman = true
                },
                new UnityPlayerEntity()
                {
                    ClanName = "StormGiants",
                    IsHuman = false
                },
                new UnityPlayerEntity()
                {
                    ClanName = "Elvallie",
                    IsHuman = false
                },
                new UnityPlayerEntity()
                {
                    ClanName = "OrcsOfKor",
                    IsHuman = false
                },
                new UnityPlayerEntity()
                {
                    ClanName = "Selentines",
                    IsHuman = false
                },
                new UnityPlayerEntity()
                {
                    ClanName = "HorseLords",
                    IsHuman = false
                },
                new UnityPlayerEntity()
                {
                    ClanName = "GreyDwarves",
                    IsHuman = false
                },
                new UnityPlayerEntity()
                {
                    ClanName = "LordBane",
                    IsHuman = false
                }
            };
        }
    }
}
