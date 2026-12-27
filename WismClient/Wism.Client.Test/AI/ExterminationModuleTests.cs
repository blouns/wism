using NUnit.Framework;
using System.Collections.Generic;
using Wism.Client.Core;
using Wism.Client.Controllers;
using Wism.Client.Test.Common;
using Wism.Client.AI.Framework;
using Wism.Client.AI.Tactical;
using Wism.Client.AI.Services;
using Wism.Client.AI.Strategic;
using Wism.Client.Modules.Infos;
using Wism.Client.Pathing;
using Wism.Client.Common;
using System.Linq;
using Wism.Client.Commands.Armies;
using Wism.Client.Commands;
using Wism.Client.AI.CommandProviders;
using Wism.Client.AI.InfluenceMaps;
using Wism.Client.MapObjects;
using System.Reflection;

namespace Wism.Client.Test.AI
{
    [TestFixture]
    public class ExterminationModuleTests
    {
        [Test]
        public void ExterminationModule_GeneratesAttackCommand_WhenEnemyAdjacent()
        {
            var controllerProvider = TestUtilities.CreateControllerProvider();
            TestUtilities.NewGame(controllerProvider, TestUtilities.DefaultTestWorld);

            var player = Game.Current.Players[0];
            var enemy = Game.Current.Players[1];

            var playerTile = World.Current.Map[6, 4];
            var enemyTile = World.Current.Map[6, 5];

            player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), playerTile);
            enemy.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), enemyTile);

            var logger = TestUtilities.CreateLogFactory().CreateLogger();
            var module = new ExterminationModule(new PathfindingService(new AStarPathingStrategy()), new AStarPathingStrategy(), controllerProvider.ArmyController, logger);

            var commands = GetTestCommands(module, World.Current, logger);
            var command = commands.FirstOrDefault();

            Assert.That(command, Is.Not.Null);
            Assert.That(commands.Any(c => c is AttackOnceCommand));
        }

        [Test]
        public void CombatEstimator_RatesStrongStackAboveWeakStack()
        {
            var controllerProvider = TestUtilities.CreateControllerProvider();
            TestUtilities.NewGame(controllerProvider, TestUtilities.DefaultTestWorld);

            var player = Game.Current.Players[0];
            var enemy = Game.Current.Players[1];

            var strongTile = World.Current.Map[5, 4];
            var weakTile = World.Current.Map[6, 4];
            var enemyTile = World.Current.Map[6, 5];

            var strongStack = new List<Wism.Client.MapObjects.Army>();
            for (var i = 0; i < 8; i++)
            {
                strongStack.Add(player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), strongTile));
                enemy.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), enemyTile);
            }

            var weakStack = new List<Wism.Client.MapObjects.Army>
            {
                player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), weakTile)
            };

            var estimator = new CombatEstimator();
            var strongEstimate = estimator.EstimateAttack(strongStack, enemyTile);
            var weakEstimate = estimator.EstimateAttack(weakStack, enemyTile);

            Assert.That(strongEstimate.WinProbability, Is.GreaterThan(weakEstimate.WinProbability));
            Assert.That(weakEstimate.WinProbability, Is.LessThan(0.40));
        }

        [Test]
        public void ExterminationModule_SkipsHopelessAdjacentAttack()
        {
            var controllerProvider = TestUtilities.CreateControllerProvider();
            TestUtilities.NewGame(controllerProvider, TestUtilities.DefaultTestWorld);

            var player = Game.Current.Players[0];
            var enemy = Game.Current.Players[1];

            var playerTile = World.Current.Map[6, 4];
            var enemyTile = World.Current.Map[6, 5];

            player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), playerTile);
            for (var i = 0; i < 8; i++)
            {
                enemy.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), enemyTile);
            }

            var logger = TestUtilities.CreateLogFactory().CreateLogger();
            var module = new ExterminationModule(new PathfindingService(new AStarPathingStrategy()), new AStarPathingStrategy(), controllerProvider.ArmyController, logger);

            var bids = module.GenerateBids(World.Current).ToList();
            var commands = GetTestCommands(module, World.Current, logger);

            Assert.That(bids, Is.Empty);
            Assert.That(commands.Any(c => c is AttackOnceCommand), Is.False);
        }

        [Test]
        public void ExterminationModule_AttacksFavorableAdjacentStack()
        {
            var controllerProvider = TestUtilities.CreateControllerProvider();
            TestUtilities.NewGame(controllerProvider, TestUtilities.DefaultTestWorld);

            var player = Game.Current.Players[0];
            var enemy = Game.Current.Players[1];

            var playerTile = World.Current.Map[6, 4];
            var enemyTile = World.Current.Map[6, 5];

            for (var i = 0; i < 8; i++)
            {
                player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), playerTile);
            }

            enemy.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), enemyTile);

            var logger = TestUtilities.CreateLogFactory().CreateLogger();
            var module = new ExterminationModule(new PathfindingService(new AStarPathingStrategy()), new AStarPathingStrategy(), controllerProvider.ArmyController, logger);

            var commands = GetTestCommands(module, World.Current, logger);

            Assert.That(commands.Any(c => c is AttackOnceCommand), Is.True);
        }

        [Test]
        public void ExterminationModule_ReturnsNullCommand_WhenNoEnemiesExist()
        {
            var controllerProvider = TestUtilities.CreateControllerProvider();
            TestUtilities.NewGame(controllerProvider, TestUtilities.DefaultTestWorld);

            var player = Game.Current.Players[0];
            var playerTile = World.Current.Map[6, 4];
            player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), playerTile);

            var logger = TestUtilities.CreateLogFactory().CreateLogger();
            var module = new ExterminationModule(new PathfindingService(new AStarPathingStrategy()), new AStarPathingStrategy(), controllerProvider.ArmyController, logger);

            var commands = GetTestCommands(module, World.Current, logger);
            Assert.That(commands, Is.Empty, "No command should be issued when there are no enemies.");
        }

        [Test]
        public void ExterminationModule_AttacksEnemyEvenIfInCity()
        {
            var controllerProvider = TestUtilities.CreateControllerProvider();
            TestUtilities.NewGame(controllerProvider, TestUtilities.DefaultTestWorld);

            var player = Game.Current.Players[0];
            var enemy = Game.Current.Players[1];

            var playerTile = World.Current.Map[6, 4];
            var enemyTile = World.Current.Map[7, 4];

            player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), playerTile);
            enemy.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), enemyTile);

            var logger = TestUtilities.CreateLogFactory().CreateLogger();
            var module = new ExterminationModule(new PathfindingService(new AStarPathingStrategy()), new AStarPathingStrategy(), controllerProvider.ArmyController, logger);

            var commands = GetTestCommands(module, World.Current, logger);
            var command = commands.FirstOrDefault();

            Assert.That(command, Is.Not.Null);
            Assert.That(commands.Any(c => c is AttackOnceCommand));
        }

        [Test]
        public void ExterminationModule_SelectsCloserArmy_WhenMultipleBidsExist()
        {
            var controllerProvider = TestUtilities.CreateControllerProvider();
            TestUtilities.NewGame(controllerProvider, TestUtilities.DefaultTestWorld);

            var player = Game.Current.Players[0];
            var enemy = Game.Current.Players[1];

            var nearTile = World.Current.Map[6, 4];
            var farTile = World.Current.Map[3, 3];
            var enemyTile = World.Current.Map[8, 6];

            var nearArmy = player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), nearTile);
            var farArmy = player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), farTile);
            enemy.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), enemyTile);

            var logger = TestUtilities.CreateLogFactory().CreateLogger();
            var module = new ExterminationModule(new PathfindingService(new AStarPathingStrategy()), new AStarPathingStrategy(), controllerProvider.ArmyController, logger);

            var bids = module.GenerateBids(World.Current).OrderByDescending(b => b.Utility).ToList();
            var bestBid = bids.FirstOrDefault();
            var commands = bestBid?.Module.GenerateCommands(bestBid.Armies, World.Current);
            var command = commands?.FirstOrDefault();

            Assert.That(command, Is.Not.Null);
            Assert.That(bestBid.Armies.Contains(nearArmy), "Expected the closer army to win the bid.");
        }

        [Test]
        public void ExterminationModule_PrefersLowerEnemyInfluenceWeakPoint_WhenCombatAndDistanceMatch()
        {
            var controllerProvider = TestUtilities.CreateControllerProvider();
            TestUtilities.NewGame(controllerProvider, TestUtilities.DefaultTestWorld);

            var player = Game.Current.Players[0];
            var enemy = Game.Current.Players[1];
            var playerTile = World.Current.Map[6, 4];
            var highInfluenceEnemyTile = World.Current.Map[6, 5];
            var weakPointEnemyTile = World.Current.Map[7, 4];

            player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), playerTile);
            enemy.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), highInfluenceEnemyTile);
            enemy.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), weakPointEnemyTile);
            var advisor = new ScriptedSpatialAdvisor();
            advisor.Set(highInfluenceEnemyTile, enemy: 0.90);
            advisor.Set(weakPointEnemyTile, enemy: 0.10);

            var logger = TestUtilities.CreateLogFactory().CreateLogger();
            var pathing = new AStarPathingStrategy();
            var module = new ExterminationModule(
                new PathfindingService(pathing),
                pathing,
                controllerProvider.ArmyController,
                new CombatEstimator(),
                GarrisonPolicy.None,
                logger,
                advisor);

            var bid = module.GenerateBids(World.Current).Single() as IStrategicBidMetadata;

            Assert.That(bid, Is.Not.Null);
            Assert.That(bid.TargetX, Is.EqualTo(weakPointEnemyTile.X));
            Assert.That(bid.TargetY, Is.EqualTo(weakPointEnemyTile.Y));
        }

        [TestCase(true, true, true)]
        [TestCase(false, true, true)]
        [TestCase(true, false, true)]
        [TestCase(false, false, true)]
        [TestCase(true, true, false)]
        [TestCase(true, false, false)]
        public void Siege_FullFriendlyApproach_DetoursOrYields(bool aStar, bool detour, bool inCity)
        {
            var providers = TestUtilities.CreateControllerProvider();
            TestUtilities.NewGame(providers, TestUtilities.DefaultTestWorld);
            IPathingStrategy strategy = aStar ? new AStarPathingStrategy() : new DijkstraPathingStrategy();
            Game.Current.PathingStrategy = strategy;
            var map = new Tile[4, 3];
            for (int x = 0; x < 4; x++)
                for (int y = 0; y < 3; y++)
                    map[x, y] = new Tile { X = x, Y = y, Terrain = Terrain.Create(
                        Wism.Client.Modules.ModFactory.FindTerrainInfo(y == 1 || detour ? "Grass" : "Water")) };
            World.CreateWorld(map);
            var player = Game.Current.GetCurrentPlayer();
            var enemy = Game.Current.Players.First(p => p != player && !p.IsDead);
            var infantry = ArmyInfo.GetArmyInfo("LightInfantry");
            var group = new List<Army>();
            for (int i = 0; i < Army.MaxArmies; i++)
            {
                group.Add(player.ConscriptArmy(infantry, map[0, 1]));
                player.ConscriptArmy(infantry, map[1, 1]);
            }
            if (inCity)
            {
                var city = City.Create(new CityInfo
                {
                    ShortName = "Objective", DisplayName = "Objective", Income = 20,
                    ProductionInfos = System.Array.Empty<ProductionInfo>()
                });
                World.Current.AddCity(city, map[2, 2]);
                enemy.ClaimCity(city);
                enemy.ConscriptArmy(infantry, map[3, 2]);
            }
            else enemy.ConscriptArmy(infantry, map[2, 1]);
            var module = new ExterminationModule(new PathfindingService(strategy), strategy,
                providers.ArmyController, TestUtilities.CreateLogFactory().CreateLogger());
            var commands = module.GenerateCommands(group, World.Current).ToList();
            if (!detour)
            {
                Assert.That(commands, Is.Empty, "Do not reserve a full approach or issue a futile move.");
                return;
            }

            var move = commands.OfType<MoveOnceCommand>().Single();
            Assert.That(map[move.X, move.Y].HasRoom(group.Count), Is.True);
            providers.ArmyController.SelectArmy(group);
            var result = ActionState.InProgress;
            for (int i = 0; i < 5 && result == ActionState.InProgress; i++)
                result = move.Execute();
            Assert.That(result, Is.EqualTo(ActionState.Succeeded));
            Assert.That(group.All(a => a.Tile.X == 1 && a.Tile.Y != 1), Is.True);
            Assert.That(map[1, 1].Armies.Count, Is.EqualTo(Army.MaxArmies));
            foreach (var unit in group) unit.MovesRemaining = 10;
            Assert.That(module.GenerateCommands(group, World.Current).OfType<PrepareForBattleCommand>(), Is.Not.Empty);
        }

        [Test]
        public void ExterminationModule_GeneratesMoveCommand_WhenEnemyNearby()
        {
            var controllerProvider = TestUtilities.CreateControllerProvider();
            TestUtilities.NewGame(controllerProvider, TestUtilities.DefaultTestWorld);

            var player = Game.Current.Players[0];
            var enemy = Game.Current.Players[1];

            var playerTile = World.Current.Map[6, 4];
            var enemyTile = World.Current.Map[8, 6];

            player.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), playerTile);
            enemy.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), enemyTile);

            var logger = TestUtilities.CreateLogFactory().CreateLogger();
            var module = new ExterminationModule(new PathfindingService(new AStarPathingStrategy()), new AStarPathingStrategy(), controllerProvider.ArmyController, logger);

            var commands = GetTestCommands(module, World.Current, logger);
            var command = commands.FirstOrDefault();

            Assert.That(command, Is.Not.Null);
            Assert.That(commands.Any(c => c is SelectArmyCommand), Is.True);
            Assert.That(commands.Any(c => c is MoveOnceCommand), Is.True);
        }

        [Test]
        public void ExterminationAI_DefeatsOrDies_TwoPlayers()
        {
            var controllerProvider = TestUtilities.CreateControllerProvider();
            var logger = TestUtilities.CreateLogFactory().CreateLogger();

            TestUtilities.NewGame(controllerProvider, TestUtilities.DefaultTestWorld);

            var attacker = Game.Current.Players[0]; // Sirians
            var defender = Game.Current.Players[1]; // LordBane

            var attackerTile = World.Current.Map[3, 4]; // Owned city (Marthos)
            var defenderTile = World.Current.Map[6, 5]; // Neutral tile not part of a city

            attacker.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), attackerTile);
            defender.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), defenderTile);

            var commander = SetupAIController(controllerProvider, logger);

            TestUtilities.StartTurn(controllerProvider);

            int lastId = controllerProvider.CommandController.GetLastCommand().Id;
            for (int attempts = 0; attempts < 30; attempts++)
            {
                if (Game.Current.GameState == GameState.Ready ||
                    Game.Current.GameState == GameState.SelectedArmy)
                {
                    commander.GenerateCommands();
                }

                var commands = controllerProvider.CommandController.GetCommandsAfterId(lastId);
                foreach (var command in commands)
                {
                    logger.LogInformation($"Command executing: {command.Id}: {command.GetType()}");

                    var result = command.Execute();
                    while (result == ActionState.InProgress)
                    {
                        result = command.Execute();
                    }

                    if (result == ActionState.Succeeded || result == ActionState.Failed)
                    {
                        logger.LogInformation($"Command completed: {command}");
                        lastId = command.Id;
                    }
                }

                if (attacker.GetArmies().Count == 0 || defender.GetArmies().Count == 0)
                {
                    break;
                }
            }

            bool victory = attacker.GetArmies().Count == 0 || defender.GetArmies().Count == 0;
            Assert.That(victory, Is.True, "One player should have defeated the other through combat.");
        }

        [Test]
        public void ExterminationAI_StackedArmy_AttacksSmallerEnemyStack()
        {
            // Debugging visualization attribute
            var method = MethodBase.GetCurrentMethod();
            var attr = method.GetCustomAttribute<AsciiVisualizerAttribute>();
            if (attr != null)
            {
                AsciiTestVisualizer.Enable(attr.DelayMilliseconds);
            }

            var controllerProvider = TestUtilities.CreateControllerProvider();
            var logger = TestUtilities.CreateLogFactory().CreateLogger();

            TestUtilities.NewGame(controllerProvider, TestUtilities.DefaultTestWorld);

            var sirians = Game.Current.Players[0];
            var lordBane = Game.Current.Players[1];

            var siriansTile = World.Current.Map[3, 4]; // Marthos
            var lordBaneTile = World.Current.Map[7, 4]; // Near BanesCitadel

            // Sirians stack: 8 light infantry
            for (int i = 0; i < 8; i++)
            {
                sirians.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), siriansTile);
            }

            // Lord Bane stack: 2 light infantry
            for (int i = 0; i < 2; i++)
            {
                lordBane.ConscriptArmy(ArmyInfo.GetArmyInfo("LightInfantry"), lordBaneTile);
            }

            var commander = SetupAIController(controllerProvider, logger);

            TestUtilities.StartTurn(controllerProvider);
            int lastId = controllerProvider.CommandController.GetLastCommand().Id;

            for (int attempts = 0; attempts < 30; attempts++)
            {
                if (Game.Current.GameState == GameState.Ready || Game.Current.GameState == GameState.SelectedArmy)
                {
                    commander.GenerateCommands();
                }

                var commands = controllerProvider.CommandController.GetCommandsAfterId(lastId);
                foreach (var command in commands)
                {
                    logger.LogInformation($"Command executing: {command.Id}: {command.GetType()}");
                    AsciiTestVisualizer.Draw();

                    var result = command.Execute();
                    while (result == ActionState.InProgress)
                    {
                        result = command.Execute();
                    }

                    if (result == ActionState.Succeeded || result == ActionState.Failed)
                    {
                        logger.LogInformation($"Command completed: {command}");
                        lastId = command.Id;
                    }
                }

                if (sirians.GetArmies().Count == 0 || lordBane.GetArmies().Count == 0)
                {
                    break;
                }
            }

            Assert.That(
                sirians.GetArmies().Count == 0 || lordBane.GetArmies().Count == 0,
                "One side should have been defeated in the stacked army battle.");
        }


        #region Helper Methods


        private AdaptaCommandProvider SetupAIController(ControllerProvider controllerProvider, IWismLogger logger)
        {
            var pathingStrategy = new AStarPathingStrategy();
            var pathfinder = new PathfindingService(pathingStrategy);
            var armyController = controllerProvider.ArmyController;            

            var exterminationModule = new ExterminationModule(pathfinder, pathingStrategy, armyController, logger);
            var aiController = new AiController(new SimpleStrategicModule(), new List<ITacticalModule> { exterminationModule });

            return new AdaptaCommandProvider(logger, aiController, controllerProvider);
        }

        private sealed class ScriptedSpatialAdvisor : ISpatialAdvisor
        {
            private readonly Dictionary<(int X, int Y), double> enemy = new Dictionary<(int X, int Y), double>();

            public void Set(Tile tile, double enemy)
            {
                this.enemy[(tile.X, tile.Y)] = enemy;
            }

            public void Update()
            {
            }

            public double GetInfluence(Tile tile) => 0.0;

            public double GetFriendly(Tile tile) => 0.0;

            public double GetEnemy(Tile tile) => tile == null ? 0.0 : GetEnemy(tile.X, tile.Y);

            public double GetTension(Tile tile) => -GetEnemy(tile);

            public double GetRawFriendly(Tile tile) => 0.0;

            public double GetRawEnemy(Tile tile) => GetEnemy(tile);

            public bool IsFrontLine(Tile tile) => false;

            public Tile GetGradientStep(Tile from, bool ascendFriendly) => from;

            public double GetFriendly(int x, int y) => 0.0;

            public double GetEnemy(int x, int y) => enemy.TryGetValue((x, y), out var value) ? value : 0.0;

            public double GetTension(int x, int y) => -GetEnemy(x, y);
        }

        private static List<ICommandAction> GetTestCommands(ITacticalModule module, World world, IWismLogger logger = null)
        {
            var bids = module.GenerateBids(world).OrderByDescending(b => b.Utility).ToList();
            var bestBid = bids.FirstOrDefault();

            if (logger != null)
            {
                foreach (var bid in bids)
                {
                    var army = bid.Armies.FirstOrDefault();
                    if (army != null)
                    {
                        logger.LogInformation($"[Test] Bid: Army at ({army.Tile.X},{army.Tile.Y}) - Utility: {bid.Utility:0.000}");
                    }
                }
            }

            var commands = bestBid?.Module.GenerateCommands(bestBid.Armies, world)?.ToList()
                           ?? new List<ICommandAction>();

            if (logger != null)
            {
                foreach (var cmd in commands)
                {
                    logger.LogInformation($"[Test] Generated command: {cmd.GetType().Name}");
                }
            }

            return commands;
        }
        #endregion
    }
}
