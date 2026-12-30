using System;
using System.Collections.Generic;
using System.Linq;
using Wism.Client.Core;
using Wism.Client.Core.Armies;
using Wism.Client.Core.Armies.MovementStrategies;
using Wism.Client.Core.Armies.TerrainTraversalStrategies;
using Wism.Client.Core.Armies.WarStrategies;
using Wism.Client.Core.Heros;
using Wism.Client.Data;
using Wism.Client.Data.Entities;
using Wism.Client.MapObjects;
using Wism.Client.Pathing;

namespace Wism.Client.Factories
{
    public static class GameFactory
    {
        public static Game Create(GameEntity settings)
        {
            if (settings is null)
            {
                throw new ArgumentNullException(nameof(settings));
            }

            Game.CreateEmpty();

            // Game settings
            Game.Current.Random = new DeterministicRandom(settings.Random.Seed);
            Game.Current.RandomSeed = settings.Random.Seed;
            Game.Current.ModKitSelection = settings.ModKitSelection;
            Game.Current.StrategicPlans = settings.StrategicPlans;
            Game.Current.WarStrategy = GetWarStrategy(settings.WarStrategy);
            Game.Current.TraversalStrategy = GetTraversalStrategy(settings.TraversalStrategies);
            Game.Current.MovementCoordinator = GetMovementCoordinator(settings.MovementStrategies);
            Game.Current.PathingStrategy = GetPathingStrategy(settings.PathingStrategy);
            Game.Current.Transition(settings.GameState);

            CreatePlayers(settings, Game.Current);

            BindClassicWater(WorldFactory.Create(settings.World));

            return Game.Current;
        }

        private static void BindClassicWater(World world)
        {
            if (!Game.Current.IsImportedClassic || world.Name != "Illuria" ||
                !Modules.WorldMapJson.Exists(Modules.ModFactory.ModPath, "Illuria")) return;

            // The scene and older saves only retain Water. Read the verified pack
            // once per world, never from a save-supplied path or during pathfinding.
            var source = Modules.WorldMapJson.Read(Modules.ModFactory.ModPath, "Illuria");
            if (source.MapXUpperBound != world.Map.GetLength(0) ||
                source.MapYUpperBound != world.Map.GetLength(1)) return;
            foreach (var cell in source.Tiles)
                if (cell.TerrainShortName == "Water")
                    world.Map[cell.X, cell.Y].ImportedShore = ClassicShore(cell.SourceRawWord);
        }

        internal static bool? ClassicShore(string word)
        {
            if (word == null || word.Length != 6 || !word.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ||
                !ushort.TryParse(word.Substring(2), System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture, out var raw)) return null;

            int tile = (raw >> 8) & 127;
            if (tile < 29 || tile > 41) return null;
            return tile != 36;
        }

        public static Game Load(GameEntity snapshot)
        {
            if (snapshot is null)
            {
                throw new ArgumentNullException(nameof(snapshot));
            }

            var previousGame = Game.CurrentOrNull;
            var previousWorld = World.CurrentOrNull;
            var previousArmyId = ArmyFactory.LastId;
            try
            {
                return LoadSnapshot(snapshot);
            }
            catch
            {
                // Reconstruction uses global lookups; failed partial objects must not
                // replace the live campaign or consume its army identifiers.
                Game.RestoreCurrent(previousGame);
                World.RestoreCurrent(previousWorld);
                ArmyFactory.LastId = previousArmyId;
                throw;
            }
        }

        public static void ValidateLoad(GameEntity snapshot)
        {
            if (snapshot is null) throw new ArgumentNullException(nameof(snapshot));
            var previousGame = Game.CurrentOrNull;
            var previousWorld = World.CurrentOrNull;
            var previousArmyId = ArmyFactory.LastId;
            try
            {
                // Exercise reconstruction without publishing a replacement campaign.
                LoadSnapshot(snapshot);
            }
            finally
            {
                Game.RestoreCurrent(previousGame);
                World.RestoreCurrent(previousWorld);
                ArmyFactory.LastId = previousArmyId;
            }
        }

        public static void ValidateSnapshotData(GameEntity snapshot)
            => ValidateSnapshotData(snapshot, null);

        /// <summary>Preflight a save against its verified content without activating that content.</summary>
        public static void ValidateSnapshotData(GameEntity snapshot, string savedModRoot)
        {
            if (snapshot == null) throw new SaveCompatibilityException("Missing saved campaign.");
            CampaignValidation.Check(snapshot);
            DefaultRecruitHeroStrategy.ValidateRecruitment(snapshot.HeroRecruitment, savedModRoot);
            if (snapshot.WarStrategy == null || snapshot.PathingStrategy == null ||
                snapshot.TraversalStrategies == null || snapshot.TraversalStrategies.Length == 0 ||
                snapshot.MovementStrategies == null || snapshot.MovementStrategies.Length == 0)
                throw new SaveCompatibilityException("The save is missing campaign strategies.");

            GetWarStrategy(snapshot.WarStrategy);
            GetTraversalStrategy(snapshot.TraversalStrategies);
            GetMovementCoordinator(snapshot.MovementStrategies);
            GetPathingStrategy(snapshot.PathingStrategy);
            foreach (var location in snapshot.World.Locations ?? Array.Empty<LocationEntity>())
                if (location.Boon != null) BoonFactory.Validate(location.Boon);
        }

        private static Game LoadSnapshot(GameEntity snapshot)
        {
            ValidateSnapshotData(snapshot);
            Wism.Client.Modules.ModFactory.EnterLoadScope();
            try
            {
                return LoadSnapshotCore(snapshot);
            }
            finally
            {
                Wism.Client.Modules.ModFactory.ExitLoadScope();
            }
        }

        private static Game LoadSnapshotCore(GameEntity snapshot)
        {
            Game.CreateEmpty();

            // Game settings
            Game.Current.Random = LoadRandom(snapshot.Random);
            Game.Current.HeroRecruitment = snapshot.HeroRecruitment?.Copy();
            Game.Current.RandomSeed = snapshot.Random.Seed;
            Game.Current.ModKitSelection = snapshot.ModKitSelection;
            Game.Current.StrategicPlans = snapshot.StrategicPlans;
            Game.Current.WarStrategy = GetWarStrategy(snapshot.WarStrategy);
            Game.Current.TraversalStrategy = GetTraversalStrategy(snapshot.TraversalStrategies);
            Game.Current.MovementCoordinator = GetMovementCoordinator(snapshot.MovementStrategies);
            Game.Current.PathingStrategy = GetPathingStrategy(snapshot.PathingStrategy);
            Game.Current.Transition(snapshot.GameState);
            Game.Current.CurrentPlayerIndex = snapshot.CurrentPlayerIndex;

            // Army blessings must resolve against the restored locations, not the previous world.
            var world = WorldFactory.Load(snapshot.World,
                out var armiesToTile,
                out var visitingToTile);
            BindClassicWater(world);

            LoadPlayers(snapshot, Game.Current,
                out var cityToPlayer,
                out var capitolToPlayer);

            LoadCities(snapshot, world, cityToPlayer, capitolToPlayer);
            LoadArmies(snapshot, armiesToTile, visitingToTile);
            RestoreCollectionOrder(snapshot, world);

            if (snapshot.VictoryOutcome != null)
                Game.Current.SetVictoryOutcome(snapshot.VictoryOutcome);
            else if (snapshot.GameState == GameState.GameOver)
                Game.Current.SetVictoryOutcome(VictoryEvaluator.EvaluateConquest(
                    world, Game.Current.Players, Game.Current.GetCurrentPlayer().Turn));

            // Older completed games retained tower flags from before the victory.
            VictoryEvaluator.RestoreVictoryTowers(Game.Current, world);

            // Factory state
            ArmyFactory.LastId = snapshot.LastArmyId;


            return Game.Current;
        }

        private static void RestoreCollectionOrder(GameEntity snapshot, World world)
        {
            for (var i = 0; i < snapshot.Players.Length; i++)
                Game.Current.Players[i].RestoreCityOrder(snapshot.Players[i].MyCitiesShortNames);

            foreach (var tileSnapshot in snapshot.World.Tiles)
            {
                var tile = world.Map[tileSnapshot.X, tileSnapshot.Y];
                RestoreArmyOrder(tile.Armies, tileSnapshot.ArmyIds);
                RestoreArmyOrder(tile.VisitingArmies, tileSnapshot.VisitingArmyIds);
            }
        }

        private static void RestoreArmyOrder(List<Army> armies, int[] armyIds)
        {
            if (armyIds == null) return;
            var byId = (armies ?? new List<Army>()).ToDictionary(army => army.Id);
            if (armyIds.Length != byId.Count || armyIds.Distinct().Count() != armyIds.Length ||
                armyIds.Any(id => !byId.ContainsKey(id)))
            {
                throw new InvalidOperationException("Saved army order does not match restored tile membership.");
            }

            if (armies == null) return;
            var ordered = armyIds.Select(id => byId[id]).ToArray();
            armies.Clear();
            armies.AddRange(ordered);
        }

        // Legacy snapshots store CLR names. Compare them as data only.
        private static bool Is<T>(AssemblyEntity entry) =>
            entry?.AssemblyName == typeof(T).Assembly.FullName && entry.TypeName == typeof(T).FullName;

        private static SaveCompatibilityException Unsupported(string kind) =>
            new SaveCompatibilityException($"Unsupported {kind} strategy in this save. Restore a compatible save.");

        private static IWarStrategy GetWarStrategy(AssemblyEntity entry) =>
            entry == null || Is<DefaultWarStrategy>(entry) ? new DefaultWarStrategy() : throw Unsupported("combat");

        private static IPathingStrategy GetPathingStrategy(AssemblyEntity entry)
        {
            if (entry == null || Is<DijkstraPathingStrategy>(entry)) return new DijkstraPathingStrategy();
            if (Is<AStarPathingStrategy>(entry)) return new AStarPathingStrategy();
            throw Unsupported("pathing");
        }

        private static ITraversalStrategy GetTraversalStrategy(AssemblyEntity[] entries)
        {
            if (entries == null) return CompositeTraversalStrategy.CreateDefault();
            var strategies = new List<ITraversalStrategy>();
            foreach (var entry in entries)
            {
                if (Is<StandardTraversalStrategy>(entry)) strategies.Add(new StandardTraversalStrategy());
                else if (Is<NavalTraversalStrategy>(entry)) strategies.Add(new NavalTraversalStrategy());
                else if (Is<HeroFlightTraversalStrategy>(entry)) strategies.Add(new HeroFlightTraversalStrategy());
                else throw Unsupported("traversal");
            }
            return new CompositeTraversalStrategy(strategies);
        }

        private static MovementStrategyCoordinator GetMovementCoordinator(AssemblyEntity[] entries)
        {
            if (entries == null) return MovementStrategyCoordinator.CreateDefault();
            var strategies = new List<IMovementStrategy>();
            foreach (var entry in entries)
            {
                if (Is<StandardMovementStrategy>(entry)) strategies.Add(new StandardMovementStrategy());
                else if (Is<NavalMovementStrategy>(entry)) strategies.Add(new NavalMovementStrategy());
                else if (Is<HeroFlightMovementStrategy>(entry)) strategies.Add(new HeroFlightMovementStrategy());
                else throw Unsupported("movement");
            }
            return new MovementStrategyCoordinator(strategies);
        }

        private static void CreatePlayers(GameEntity settings, Game current)
        {
            var players = settings.Players;
            current.Players = new List<Player>();
            for (var i = 0; i < players.Length; i++)
            {
                current.Players.Add(PlayerFactory.Create(players[i]));
            }
        }

        private static void LoadArmies(GameEntity snapshot, Dictionary<int, Tile> armiesToTile,
            Dictionary<int, Tile> visitingToTile)
        {
            var allArmies = Game.Current.GetAllArmies();
            foreach (var army in allArmies)
            {
                // Tiles for armies and visiting armies
                if (armiesToTile.ContainsKey(army.Id))
                {
                    var tile = armiesToTile[army.Id];
                    tile.AddArmies(new List<Army> { army }, claimNearbyTowers: false);
                }
                else if (visitingToTile.ContainsKey(army.Id))
                {
                    var tile = visitingToTile[army.Id];
                    tile.AddVisitingArmies(new List<Army> { army });
                }
            }

            // Older Classic saves lack arrival history. Offer full-move idle troops only
            // at their own defended city, leaving orders and membership untouched.
            if (Game.Current.IsImportedClassic)
            {
                var unknown = new HashSet<int>(snapshot.Players.Where(p => p.IsHuman)
                    .SelectMany(p => p.Armies ?? Array.Empty<ArmyEntity>())
                    .Where(a => !a.NewAtGarrison.HasValue && !a.IsDefending && a.MovesRemaining == a.Moves)
                    .Select(a => a.Id));
                foreach (var army in allArmies)
                {
                    if (unknown.Contains(army.Id) && army.Tile?.City?.Clan == army.Clan &&
                        army.Tile.GetAllArmies().Any(a => a.Player == army.Player && a.IsDefending))
                        army.NewAtGarrison = true;
                }
            }

            // Restore the recorded selection, not the player's army insertion order.
            var selectedIds = snapshot.SelectedArmyIds;
            if (selectedIds == null || selectedIds.Length == 0) return;
            var byId = allArmies.ToDictionary(army => army.Id);
            if (selectedIds.Distinct().Count() != selectedIds.Length || selectedIds.Any(id => !byId.ContainsKey(id)))
                throw new InvalidOperationException("Saved selection contains duplicate or missing armies.");
            var selected = selectedIds.Select(id => byId[id]).ToList();
            if (selected.Any(army => army.Player != Game.Current.GetCurrentPlayer()))
                throw new InvalidOperationException("Saved selection contains another player's armies.");
            Game.Current.SelectArmiesInternal(selected);
        }

        private static void LoadCities(GameEntity snapshot, World world,
            Dictionary<string, Player> cityToPlayer,
            Dictionary<string, Player> capitolToPlayer)
        {
            if (snapshot.World.Cities != null)
            {
                foreach (var citySnapshot in snapshot.World.Cities)
                {
                    var city = CityFactory.LoadCity(citySnapshot, world);
                    RestoreGeneratedGarrisonIdentity(snapshot, citySnapshot, city);

                    // Add late-bound properties
                    if (cityToPlayer.ContainsKey(city.ShortName))
                    {
                        cityToPlayer[city.ShortName].AddCity(city);
                    }

                    if (capitolToPlayer.ContainsKey(city.ShortName))
                    {
                        capitolToPlayer[city.ShortName].Capitol = city;
                    }
                }

                foreach (var citySnapshot in snapshot.World.Cities)
                {
                    CityFactory.LoadBarracks(citySnapshot, world);
                }
            }
        }

        private static void RestoreGeneratedGarrisonIdentity(
            GameEntity snapshot,
            CityEntity citySnapshot,
            City city)
        {
            if (Game.Current.Players.Exists(p => p.Clan.ShortName == citySnapshot.ClanShortName))
            {
                return;
            }

            var tileSnapshot = snapshot.World.Tiles[
                citySnapshot.X + citySnapshot.Y * snapshot.World.MapXUpperBound];
            var persistedIds = tileSnapshot.ArmyIds;
            var generatedArmies = city.Tile.Armies;

            if (persistedIds == null || persistedIds.Length == 0)
            {
                if (generatedArmies != null && generatedArmies.Count > 0)
                {
                    city.Tile.RemoveArmies(new List<Army>(generatedArmies));
                }

                return;
            }

            if (persistedIds.Length != 1 || generatedArmies == null || generatedArmies.Count != 1)
            {
                throw new InvalidOperationException(
                    $"Neutral city '{citySnapshot.CityShortName}' has an unsupported persisted garrison shape.");
            }

            generatedArmies[0].Id = persistedIds[0];
        }

        /// <summary>
        ///     Loads the persisted random state without sharing it with the snapshot.
        /// </summary>
        /// <param name="snapshot">RandomEntity to load</param>
        /// <returns>New Random based on the snapshot</returns>
        private static Random LoadRandom(RandomEntity snapshot)
        {
            if (snapshot.SeedArray != null)
            {
                return new DeterministicRandom(snapshot.SeedArray, snapshot.Inext, snapshot.Inextp);
            }

            if (snapshot.Random != null)
            {
                return Cloner.Clone(snapshot.Random);
            }

            return new DeterministicRandom(snapshot.Seed);
        }

        private static void LoadPlayers(GameEntity snapshot, Game current,
            out Dictionary<string, Player> cityToPlayer,
            out Dictionary<string, Player> capitolToPlayer)
        {
            cityToPlayer = new Dictionary<string, Player>();
            capitolToPlayer = new Dictionary<string, Player>();

            var players = snapshot.Players;
            current.Players = new List<Player>();
            for (var i = 0; i < players.Length; i++)
            {
                var player = PlayerFactory.Load(players[i],
                    out var playerCities,
                    out var playerCapitols);
                current.Players.Add(player);

                foreach (var pair in playerCities)
                {
                    cityToPlayer.Add(pair.Key, pair.Value);
                }

                foreach (var pair in playerCapitols)
                {
                    capitolToPlayer.Add(pair.Key, pair.Value);
                }
            }
        }
    }
}
