using System;
using System.Collections.Generic;
using System.Linq;
using Wism.Client.Common;
using Wism.Client.Comparers;
using Wism.Client.Core.Armies;
using Wism.Client.Core.Armies.MovementStrategies;
using Wism.Client.Core.Armies.TerrainTraversalStrategies;
using Wism.Client.Core.Armies.WarStrategies;
using Wism.Client.Data;
using Wism.Client.Data.Entities;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;
using Wism.Client.Pathing;

namespace Wism.Client.Core
{
    public class Game
    {
        // Default random seed (the year Warlords was born!)
        public const int DefaultRandomSeed = 1990;

        // Singleton instance
        private static Game current;

        internal static Game CurrentOrNull => current;

        internal static void RestoreCurrent(Game previous) => current = previous;
        private readonly HashSet<Tile> quitArmySet = new HashSet<Tile>();

        private List<Tile> nextArmyQueue = new List<Tile>();
        private List<Army> selectedArmies;

        /// <summary>
        ///     Active game players
        /// </summary>
        public List<Player> Players { get; set; }

        /// <summary>
        ///     Gets or sets the randomization generator used for the game
        /// </summary>
        /// <remarks>
        ///     IMPORTANT: *ALL* use of randomization that affects game state *MUST* use
        ///     this and only this for randomization. Otherwise, remote players will be
        ///     out of sync with the game state.
        /// </remarks>
        public Random Random { get; set; }

        /// <summary>
        ///     Random number seed
        /// </summary>
        public int RandomSeed { get; set; }

        // All seats draw from the same order, but each campaign owns its cursor.
        internal HeroRecruitmentEntity HeroRecruitment { get; set; }

        public ModKitSelectionEntity ModKitSelection { get; set; }

        internal bool IsImportedClassic =>
            string.Equals(ModKitSelection?.ModRootId, "warlords-classic", StringComparison.OrdinalIgnoreCase);

        public StrategicPlanEntity[] StrategicPlans { get; set; }

        /// <summary>
        ///     Gets or sets the strategy used for battles
        /// </summary>
        public IWarStrategy WarStrategy { get; set; }

        /// <summary>
        ///     Gets or sets the strategy used for terrain traversal
        /// </summary>
        public ITraversalStrategy TraversalStrategy { get; set; }

        /// <summary>
        ///     Gets or sets the pathing strategy for army movement
        /// </summary>
        public IPathingStrategy PathingStrategy { get; set; }

        /// <summary>
        ///     Gets or sets the seer that describes the strategies applicable movement
        /// </summary>
        public MovementStrategyCoordinator MovementCoordinator { get; set; }

        /// <summary>
        ///     Current GameState
        /// </summary>
        public GameState GameState { get; private set; }

        public bool IgnoreGameOver { get; set; }

        public VictoryOutcomeSnapshot VictoryOutcome { get; private set; }

        /// <summary>
        ///     Returns the current game instance as a Singleton
        /// </summary>
        public static Game Current
        {
            get
            {
                if (current == null)
                {
                    throw new InvalidOperationException("No current game exists.");
                }

                return current;
            }
        }

        internal int CurrentPlayerIndex { get; set; }

        /// <summary>
        ///     Test if the game has been initialized.
        /// </summary>
        /// <returns>True if so; otherwise False</returns>
        public static bool IsInitialized()
        {
            return current != null;
        }

        /// <summary>
        ///     Unload the current game
        /// </summary>
        public static void Unload()
        {
            current = null;
        }

        /// <summary>
        ///     Take a gave snapshot with all game state.
        /// </summary>
        /// <returns>Game snapshot</returns>
        /// <remarks>
        ///     Creates a graph of entities comprising the entire game state
        ///     to be persisted, saved, or shared.
        /// </remarks>
        public GameEntity Snapshot()
        {
            return GamePersistance.SnapshotGame(this);
        }

        /// <summary>
        ///     Gets all armies in the world for each player
        /// </summary>
        /// <returns></returns>
        public List<Army> GetAllArmies()
        {
            var armies = new List<Army>();
            foreach (var player in this.Players)
            {
                armies.AddRange(player.GetArmies());
            }

            return armies;
        }

        /// <summary>
        ///     Gets the current player based on their turn
        /// </summary>
        /// <returns>Player whose turn it is now</returns>
        public Player GetCurrentPlayer()
        {
            if (this.Players == null || this.Players.Count == 0)
            {
                throw new InvalidOperationException("Players have not been initialized.");
            }

            return this.Players[this.CurrentPlayerIndex];
        }

        /// <summary>
        ///     Gets the next alive player in seat order without changing the turn.
        /// </summary>
        /// <returns>
        ///     The first alive seat after the current one, wrapping around the roster. When every
        ///     other seat is dead this is the current player if alive, otherwise null.
        /// </returns>
        /// <exception cref="InvalidOperationException">The roster has not been initialized.</exception>
        /// <remarks>
        ///     Visits each seat at most once, so dead seats can never make the lookup spin.
        /// </remarks>
        public Player GetNextPlayer()
        {
            // Throws when the roster has not been initialized.
            this.GetCurrentPlayer();
            var count = this.Players.Count;

            // Seats after the current one, wrapping around and ending on the current seat.
            for (var offset = 1; offset <= count; offset++)
            {
                var candidate = this.Players[(this.CurrentPlayerIndex + offset) % count];
                if (!candidate.IsDead)
                {
                    return candidate;
                }
            }

            // Every seat, including the current one, is dead.
            return null;
        }

        /// <summary>
        ///     Transition to a new game state
        /// </summary>
        /// <param name="newState">State to transition to</param>
        public void Transition(GameState newState)
        {
            // Only loading/creating a different Game may leave a terminal campaign.
            if (this.GameState == GameState.GameOver)
                return;
            this.GameState = newState;
        }

        public void SetVictoryOutcome(VictoryOutcomeSnapshot outcome)
        {
            this.VictoryOutcome = outcome ?? throw new ArgumentNullException(nameof(outcome));
        }

        /// <summary>
        ///     End the players turn.
        /// </summary>
        /// <remarks>
        ///     Resets moves, triggers production, and allows for other clans
        ///     to complete their turns.
        /// </remarks>
        public void EndTurn()
        {
            if (this.GameState == GameState.GameOver)
                return;
            // End current players turn
            this.DeselectArmies();
            this.CommitAllVisitingArmies();
            this.nextArmyQueue.Clear();
            this.quitArmySet.Clear();
            var player = this.GetCurrentPlayer();
            player.EndTurn();
            if (!this.IgnoreGameOver)
            {
                foreach (var defeated in this.Players.Where(candidate =>
                    !candidate.IsDead && candidate.GetCities().Count == 0).ToArray())
                {
                    defeated.Eliminate();
                }
            }

            var nextSelected = this.SelectNextPlayer();
            if (nextSelected && (this.IgnoreGameOver || this.Players.Count(candidate => !candidate.IsDead) > 1))
            {
                this.Transition(GameState.StartingTurn);
            }
            else
            {
                this.HandleGameOver();
            }
        }

        /// <summary>
        ///     Select the next Player who is still in the fight.
        /// </summary>
        /// <returns>True if next player selected; False if there are no other players left</returns>
        private bool SelectNextPlayer()
        {
            var lastPlayerIndex = this.CurrentPlayerIndex;

            // Find next player that is still in the fight
            this.CurrentPlayerIndex = (this.CurrentPlayerIndex + 1) % this.Players.Count;
            this.CurrentPlayerIndex = this.Players.FindIndex(this.CurrentPlayerIndex, p => !p.IsDead);
            if (this.CurrentPlayerIndex == -1)
            {
                // Not found in first pass; look starting from beginning of list                
                this.CurrentPlayerIndex = this.Players.FindIndex(p => !p.IsDead);
            }

            // This may roll back to the original player (player wins); so return False in that case
            if (this.CurrentPlayerIndex < 0)
            {
                this.CurrentPlayerIndex = lastPlayerIndex;
                return false;
            }
            return lastPlayerIndex != this.CurrentPlayerIndex;
        }

        /// <summary>
        ///     Process production, new heros, evaluate if player is alive, etc.
        /// </summary>
        public void StartTurn()
        {
            if (this.GameState == GameState.GameOver)
                return;
            this.CommitAllVisitingArmies();
            var player = this.GetCurrentPlayer();

            if (player.GetCities().Count == 0 &&
                !this.IgnoreGameOver)
            {
                // You are no longer in the fight!
                player.Eliminate();
                this.Transition(GameState.Ready);
                return;
            }

            player.StartTurn();

            // Select the next army if one is available
            if (!this.SelectNextArmy())
            {
                this.Transition(GameState.Ready);
            }
        }

        /// <summary>
        ///     Selects the next army with moves remaining
        /// </summary>
        /// <returns>True if a new army has been selected; otherwise, False</returns>
        public bool SelectNextArmy()
        {
            if (this.GameState != GameState.Ready &&
                this.GameState != GameState.SelectedArmy)
            {
                return false;
            }

            var rebuilt = false;
            while (true)
            {
                if (this.nextArmyQueue.Count == 0)
                {
                    if (rebuilt) return false;
                    this.nextArmyQueue = this.GetTilesWithArmiesWithMoves(this.GetCurrentPlayer());
                    rebuilt = true;
                    if (this.nextArmyQueue.Count == 0) return false;
                }

                this.DeselectArmies();
                while (this.nextArmyQueue.Count > 0)
                {
                    var tileWithArmies = this.nextArmyQueue[0];
                    this.nextArmyQueue.RemoveAt(0);
                    if (tileWithArmies == null || this.quitArmySet.Contains(tileWithArmies)) continue;
                    var stack = tileWithArmies.GetAllArmies().Where(army =>
                        !army.IsDead && army.Tile == tileWithArmies &&
                        army.Player == this.GetCurrentPlayer()).ToList();
                    // Keep established stacks together. Cycle only new arrivals beside a sentry.
                    if (stack.Any(army => army.IsDefending))
                        stack.RemoveAll(army => !army.NewAtGarrison || army.IsDefending || army.MovesRemaining <= 0);
                    if (stack.Count == 0 || stack.Any(army => army.MovesRemaining <= 0)) continue;
                    this.SelectArmies(stack);
                    return true;
                }
                // Movement or capture can invalidate every remaining cached tile.
                // Refresh at most once in this call, not on a second user action.
            }
        }

        /// <summary>
        ///     Get the current selected armies
        /// </summary>
        /// <returns>Armies that are selected</returns>
        public List<Army> GetSelectedArmies()
        {
            if (!this.ArmiesSelected())
            {
                return null;
            }

            // return a copy of the list
            return new List<Army>(this.selectedArmies);
        }

        /// <summary>
        ///     Sets the given armies as currently selected
        /// </summary>
        /// <param name="armies">Armies to select</param>
        /// <remarks>
        ///     Selecting an army moves its state on its Tile from Armies to VisitingArmies.
        /// </remarks>
        public void SelectArmies(List<Army> armies)
        {
            if (armies == null)
                throw new ArgumentNullException(nameof(armies));

            if (this.GameState != GameState.Ready && 
                this.GameState != GameState.SelectedArmy)
                return;

            if (armies.Count == 0 || armies.Any(a => a == null || a.IsDead || a.Tile == null) ||
                armies.Distinct().Count() != armies.Count ||
                armies.Any(a => a.Tile != armies[0].Tile || !a.Tile.GetAllArmies().Contains(a)))
                throw new ArgumentException("Selection must contain distinct living armies on one tile.", nameof(armies));

            var player = this.GetCurrentPlayer();
            if (!armies.TrueForAll(a => a.Player.Clan == player.Clan))
                throw new InvalidOperationException("Only current player's armies can be selected.");

            var tile = armies[0].Tile;

            // Resolve conflict or restore selection if matching
            // HACK: Potential for VisitingArmies to get out of sync with SelectedArmies
            //       This is a workaround for now; but should be fixed in the future.
            if (tile.HasVisitingArmies())
            {
                var visiting = tile.VisitingArmies;
                if (visiting.Count == armies.Count && !armies.Except(visiting).Any())
                {
                    if (!this.ArmiesSelected())
                    {
                        tile.CommitVisitingArmies();
                    }
                    else
                    {
                        this.Transition(GameState.SelectedArmy);
                        return;
                    }

                }
                else
                {
                    throw new InvalidOperationException(
                        $"Tile already has different visiting armies: {ArmiesToString(visiting)}");
                }
            }

            // Deselect current selection if switching
            if (this.ArmiesSelected())
            {
                this.DeselectArmies();
            }

            // Perform the transfer
            tile.VisitingArmies = new List<Army>(armies);
            tile.VisitingArmies.Sort(new ByArmyViewingOrder());
            foreach (var army in tile.VisitingArmies)
                tile.Armies.Remove(army);

            tile.Armies = tile.HasArmies() ? tile.Armies : null;

            this.SelectArmiesInternal(tile.VisitingArmies);
            this.Transition(GameState.SelectedArmy);
        }


        internal void SelectArmiesInternal(List<Army> armies)
        {
            this.selectedArmies = new List<Army>(armies);
            this.selectedArmies.ForEach(a => a.IsDefending = false);
            this.quitArmySet.Remove(armies[0].Tile);
        }

        /// <summary>
        ///     Removes the given armies from currently selected armies
        /// </summary>
        /// <param name="armies">Armies to remove</param>
        public void RemoveSelectedArmies(List<Army> armies)
        {
            if (!this.ArmiesSelected() || armies == null || armies.Count == 0)
            {
                return;
            }

            var tile = armies[0].Tile;
            if (tile != null && tile.ContainsVisitingArmies(armies))
            {
                tile.RemoveVisitingArmies(armies);
            }

            // Remove from selected armies
            armies.ForEach(a => this.selectedArmies.Remove(a));
            if (this.selectedArmies.Count == 0)
            {
                this.selectedArmies = null;
                // Combat/movement own their intermediate states; idle selection cannot outlive its last army.
                if (this.GameState == GameState.SelectedArmy) this.Transition(GameState.Ready);
            }
        }

        /// <summary>
        ///     Test if there are any armies currently selected.
        /// </summary>
        /// <returns>True if armies are selected; otherwise False</returns>
        public bool ArmiesSelected()
        {
            return (this.GameState == GameState.SelectedArmy ||
                    this.GameState == GameState.MovingArmy ||
                    this.GameState == GameState.AttackingArmy ||
                    this.GameState == GameState.CompletedBattle) &&
                   this.selectedArmies != null &&
                   this.selectedArmies.Count > 0;
        }

        /// <summary>
        ///     Deselect the selected armies.
        /// </summary>
        public void DeselectArmies()
        {
            if (!this.ArmiesSelected())
            {
                return;
            }

            // Simplify deselect for attack scenarios
            var armiesToDeselect = RemoveDeadArmies(this.selectedArmies);
            if (armiesToDeselect.Count == 0)
            {
                this.selectedArmies = null;
                this.Transition(GameState.Ready);
                return;
            }

            // Deselect
            foreach (var group in armiesToDeselect
                         .Where(army => army.Tile != null && army.Tile.HasVisitingArmies())
                         .GroupBy(army => army.Tile))
            {
                group.Key.CommitVisitingArmies();
            }

            this.selectedArmies = null;
            this.Transition(GameState.Ready);
        }

        private void CommitAllVisitingArmies()
        {
            if (World.Current.Map == null)
            {
                return;
            }

            foreach (var tile in World.Current.Map)
            {
                if (tile.HasVisitingArmies())
                {
                    tile.CommitVisitingArmies();
                }
            }

            this.selectedArmies = null;
        }

        /// <summary>
        ///     Set the armies into defensive sentry mode
        /// </summary>
        public void DefendSelectedArmies()
        {
            if (!this.ArmiesSelected())
            {
                return;
            }

            this.selectedArmies.ForEach(a => a.Defend());
            this.DeselectArmies();
        }

        /// <summary>
        ///     "Quit" selecting these armies for one turn
        /// </summary>
        public void QuitSelectedArmies()
        {
            if (!this.ArmiesSelected())
            {
                return;
            }

            var tileWithArmiesToQuit = this.selectedArmies[0].Tile;
            this.quitArmySet.Add(tileWithArmiesToQuit);
            this.nextArmyQueue.Remove(tileWithArmiesToQuit);

            this.DeselectArmies();
        }

        /// <summary>
        ///     Create test-only default players for the game
        /// </summary>
        public static void CreateDefaultPlayers()
        {
            // Default two players for now
            var clanInfo = ClanInfo.GetClanInfo("Sirians");
            var clan = Clan.Create(clanInfo);
            var player1 = Player.Create(clan);
            Current.Players.Add(player1);

            clanInfo = ClanInfo.GetClanInfo("LordBane");
            clan = Clan.Create(clanInfo);
            var player2 = Player.Create(clan);
            Current.Players.Add(player2);

            Current.CurrentPlayerIndex = 0;
        }

        /// <summary>
        ///     Create test-only defaults for the game
        /// </summary>
        public static void CreateDefaultGame()
        {
            CreateDefaultGame(ModFactory.WorldPath);
        }

        /// <summary>
        ///     /// Create test-only defaults for the game
        /// </summary>
        /// <param name="worldName">World to use</param>
        public static void CreateDefaultGame(string worldName)
        {
            current = new Game
            {
                RandomSeed = DefaultRandomSeed,
                Random = new DeterministicRandom(DefaultRandomSeed),
                WarStrategy = new DefaultWarStrategy(),
                TraversalStrategy = CompositeTraversalStrategy.CreateDefault(),
                MovementCoordinator = MovementStrategyCoordinator.CreateDefault(),
                PathingStrategy = new DijkstraPathingStrategy(),
                Players = new List<Player>()
            };

            // Setup default players for testing
            CreateDefaultPlayers();

            World.CreateWorld(worldName);
        }

        /// <summary>
        ///     Create an empty game
        /// </summary>
        public static void CreateEmpty()
        {
            current = new Game();
        }

        #region Helper methods

        /// <summary>
        ///     Getes a list of tiles that have armies that can be moved
        /// </summary>
        /// <param name="player">Current player</param>
        /// <returns>List of tiles</returns>
        /// <remarks>
        ///     Armies that have been marked to "defend" or "quit" will
        ///     be skipped.
        /// </remarks>
        private List<Tile> GetTilesWithArmiesWithMoves(Player player)
        {
            var tiles = new HashSet<Tile>();
            var armies = player.GetArmies();

            foreach (var army in armies)
            {
                if (!army.IsDefending &&
                    army.MovesRemaining > 0 &&
                    !this.quitArmySet.Contains(army.Tile))
                {
                    tiles.Add(army.Tile);
                }
            }

            return new List<Tile>(tiles);
        }

        private static List<Army> RemoveDeadArmies(List<Army> armies)
        {
            if (armies == null)
            {
                return new List<Army>();
            }

            return armies
                .Where(army => army != null && !army.IsDead)
                .ToList();
        }

        private static string ArmiesToString(List<Army> armies)
        {
            return $"Armies[{armies.Count}:{armies[0]}]";
        }

        private void HandleGameOver()
        {
            this.SetVictoryOutcome(VictoryEvaluator.EvaluateConquest(
                World.Current, this.Players, this.GetCurrentPlayer().Turn));
            this.Transition(GameState.GameOver);
            VictoryEvaluator.RestoreVictoryTowers(this, World.Current);
        }

        #endregion
    }
}
