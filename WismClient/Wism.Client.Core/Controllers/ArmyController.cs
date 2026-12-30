using System;
using System.Collections.Generic;
using System.Linq;
using Wism.Client.Common;
using Wism.Client.Comparers;
using Wism.Client.Core;
using Wism.Client.MapObjects;

namespace Wism.Client.Controllers
{
    public enum MoveResult
    {
        Moved,
        InsuffientMoves,
        Blocked
    }

    public enum AttackResult
    {
        NotStarted,
        AttackerWinsRound,
        AttackerWinsBattle,
        DefenderWinsRound,
        DefenderWinBattle
    }

    public class ArmyController
    {
        private readonly IWismLogger logger;

        public ArmyController(IWismLoggerFactory loggerFactory)
        {
            if (loggerFactory is null)
            {
                throw new ArgumentNullException(nameof(loggerFactory));
            }

            this.logger = loggerFactory.CreateLogger();
        }

        public ActionState PrepareForBattle()
        {
            if (!Game.Current.ArmiesSelected())
            {
                this.logger.LogInformation("Cannot prepare for battle when no armies are selected.");
                return ActionState.Failed;
            }

            if (Game.Current.GetSelectedArmies().Any(army => army.MovesRemaining < 2))
            {
                this.logger.LogInformation("Cannot prepare for battle with fewer than two moves per army.");
                return ActionState.Failed;
            }

            this.logger.LogInformation("Transitioning to AttackingArmy state.");
            Game.Current.Transition(GameState.AttackingArmy);

            return ActionState.Succeeded;
        }

        public void QuitArmy(List<Army> armies)
        {
            this.logger.LogInformation("Quitting armies to be skipped for one turn.");
            Game.Current.QuitSelectedArmies();
        }

        public void DefendArmy(List<Army> armies)
        {
            this.logger.LogInformation("Setting armies to defensive sentry.");
            Game.Current.DefendSelectedArmies();
        }

        public bool SelectNextArmy()
        {
            this.logger.LogInformation("Selecting next non-defending army with moves.");
            return Game.Current.SelectNextArmy();
        }

        /// <summary>
        ///     Attempt to move the given army to the (x,y) destination.
        /// </summary>
        public MoveResult TryMove(List<Army> armiesToMove, Tile targetTile)
        {
            if (targetTile is null)
            {
                throw new ArgumentNullException(nameof(targetTile));
            }

            if (armiesToMove is null || armiesToMove.Count == 0)
            {
                throw new ArgumentNullException(nameof(armiesToMove));
            }

            // Can we traverse in that terrain?            
            if (!targetTile.CanTraverseHere(armiesToMove))
            {
                if (Log.InformationEnabled)
                    this.logger.LogInformation($"{ArmiesToString(armiesToMove)} cannot traverse {targetTile}");
                Game.Current.Transition(GameState.SelectedArmy);
                return MoveResult.Blocked;
            }

            // Do we have enough moves?
            // Note: The Movement Coordinator accounts for armies riding or in a boat or on a flying creature
            if (!Game.Current.MovementCoordinator.HasSufficientMovesAdjacentTile(armiesToMove, targetTile))
            {
                if (Log.InformationEnabled)
                    this.logger.LogInformation(
                        $"{ArmiesToString(armiesToMove)} has insuffient moves to reach {targetTile}");
                var selected = Game.Current.GetSelectedArmies();
                if (selected != null && selected.Count == armiesToMove.Count &&
                    selected.All(armiesToMove.Contains))
                {
                    Game.Current.QuitSelectedArmies();
                }
                else
                {
                    Game.Current.DeselectArmies();
                }
                return MoveResult.InsuffientMoves;
            }

            var targetArmies = targetTile.GetAllArmies();
            var hostileCityArmies = targetTile.HasCity()
                ? targetTile.City.GetTiles()
                    .SelectMany(tile => tile.GetAllArmies())
                    .Where(army => army.Clan != armiesToMove[0].Clan)
                    .ToList()
                : new List<Army>();
            if (hostileCityArmies.Count > 0)
            {
                if (Log.InformationEnabled)
                    this.logger.LogInformation(
                        $"Army cannot move {ArmiesToString(armiesToMove)} to {targetTile} " +
                        $"as {targetTile.City} is occupied by {hostileCityArmies[0].Clan}");
                Game.Current.Transition(GameState.SelectedArmy);
                return MoveResult.Blocked;
            }

            if (targetArmies.Count > 0)
            {
                // Does the tile have room for the unit of the same team?
                if (targetArmies[0].Clan == armiesToMove[0].Clan &&
                    !targetTile.HasRoom(armiesToMove.Count))
                {
                    if (Log.InformationEnabled)
                        this.logger.LogInformation($"{targetTile} has too many units to move there");
                    Game.Current.Transition(GameState.SelectedArmy);
                    return MoveResult.Blocked;
                }

                // Is it an enemy tile?
                if (targetArmies.Any(army => army.Clan != armiesToMove[0].Clan))
                {
                    if (Log.InformationEnabled)
                        this.logger.LogInformation(
                            $"Army cannot move {ArmiesToString(armiesToMove)} to {targetTile} " +
                            $"as it occupied by {targetArmies[0].Clan}");
                    Game.Current.Transition(GameState.SelectedArmy);
                    return MoveResult.Blocked;
                }
            }

            // We are clear to advance!
            if (Log.InformationEnabled)
                this.logger.LogInformation($"Moving {ArmiesToString(armiesToMove)} to {targetTile}");
            MoveSelectedArmies(armiesToMove, targetTile);

            return MoveResult.Moved;
        }

        /// <summary>
        ///     Advance the army one step along the shortest route.
        /// </summary>
        /// <param name="armiesToMove">Armies to move</param>
        /// <param name="targetTile">Tile to move towards</param>
        /// <param name="path">Path to the tile (null input will find a new route)</param>
        /// <param name="distance">Distance in moves to tile</param>
        /// <returns>
        ///     Action state:
        ///     * Success if move completed
        ///     * Failed if blocked or out of moves
        ///     * In-Progress if destination not yet reached
        /// </returns>
        public ActionState MoveOneStep(List<Army> armiesToMove, Tile targetTile, ref IList<Tile> path,
            out float distance)
        {
            if (armiesToMove is null || armiesToMove.Count == 0)
            {
                throw new ArgumentNullException(nameof(armiesToMove));
            }

            if (targetTile is null)
            {
                throw new ArgumentNullException(nameof(targetTile));
            }

            // Have we arrived at our destination?
            if (AtDestination(path))
            {
                this.PrepareArmiesForArrival(armiesToMove, path, out distance);
                return ActionState.Succeeded;
            }

            // Get a route
            var myDistance = 0.0f;
            var myPath = path;
            if (NoPathYet(myPath))
            {
                myPath = this.FindPath(armiesToMove, targetTile, ref myDistance);
                if (myPath == null || myPath.Count == 0)
                {
                    // Impossible route
                    distance = myDistance;
                    return ActionState.Failed;
                }

                // Army was already at the destination when FindPath was called
                if (AtDestination(myPath))
                {
                    this.PrepareArmiesForArrival(armiesToMove, myPath, out distance);
                    path = myPath;
                    return ActionState.Succeeded;
                }
            }

            // Now we have a route; move ahead
            ActionState result;
            var lead = Log.InformationEnabled ? armiesToMove[0] : null;
            var origin = lead?.Tile;
            var moveResult = this.TryMove(armiesToMove, myPath[1]);
            if (moveResult == MoveResult.Moved)
            {
                if (Log.InformationEnabled)
                    this.logger.LogInformation($"Moved {ArmiesToString(armiesToMove)} to {lead?.Tile} leadFrom={origin} goal={targetTile}");

                // Pop the starting location and return updated path and distance
                myPath.RemoveAt(0);
                myDistance = CalculateDistance(armiesToMove, myPath);
                result = ActionState.InProgress;
            }
            else if (moveResult == MoveResult.InsuffientMoves)
            {
                // Could not move due to lack of moves remaining
                this.logger.LogWarning($"Could not move due to lack of moves remaining to: {myPath[1]}");
                result = ActionState.Failed;
            }
            else
            {
                this.logger.LogWarning($"Move was blocked: {myPath[1]}");
                myPath = null;
                myDistance = 0;
                result = ActionState.Failed;
            }

            path = myPath;
            distance = myDistance;
            return result;
        }

        private IList<Tile> FindPath(List<Army> armiesToMove, Tile targetTile, ref float distance)
        {
            IList<Tile> path;

            // Calculate the shortest route
            var pathingStrategy = Game.Current.PathingStrategy;
            pathingStrategy.FindShortestRoute(World.Current.Map, armiesToMove, targetTile, out path, out _);

            if (path == null || path.Count == 0)
            {
                // Impossible route
                if (Log.InformationEnabled)
                    this.logger.LogInformation(
                        $"Path between {ArmiesToString(armiesToMove)} and {targetTile} is impassable.");

                distance = 0.0f;
                path = null;
                Game.Current.Transition(GameState.SelectedArmy);
            }

            return path;
        }

        private static bool NoPathYet(IList<Tile> myPath)
        {
            return myPath == null;
        }

        private static bool AtDestination(IList<Tile> path)
        {
            return path != null && path.Count == 1;
        }

        private void PrepareArmiesForArrival(List<Army> armiesToMove, IList<Tile> path, out float distance)
        {
            if (Log.InformationEnabled)
                this.logger.LogInformation($"{ArmiesToString(armiesToMove)} arrived at its destination.");
            path.Clear();
            distance = 0;

            Game.Current.Transition(GameState.SelectedArmy);
            if (Game.Current.MovementCoordinator.GetArmiesWithApplicableMoves(armiesToMove, armiesToMove[0].Tile)
                .Any(a => a.MovesRemaining == 0))
            {
                Game.Current.DeselectArmies();
            }
        }

        /// <summary>
        ///     Selects the army to prepare to move or attack (changes from "Armies" to "VisitingArmies").
        /// </summary>
        /// <param name="armies">Armies to select</param>
        public void SelectArmy(List<Army> armies)
        {
            if (armies is null || armies.Count == 0)
            {
                throw new ArgumentNullException(nameof(armies));
            }

            Game.Current.SelectArmies(armies);
        }

        /// <summary>
        ///     Deselects armies (changes from "VisitingArmies" to "Armies").
        /// </summary>
        /// <param name="armies">Armies to commit to current tile</param>
        public void DeselectArmy(List<Army> armies)
        {
            if (armies is null || armies.Count == 0)
            {
                throw new ArgumentNullException(nameof(armies));
            }

            Game.Current.DeselectArmies();
        }

        public AttackResult AttackOnce(List<Army> armiesToAttackWith, Tile targetTile)
        {
            AttackResult result;
            var attackingFromTile = armiesToAttackWith[0].Tile;

            if (armiesToAttackWith is null || armiesToAttackWith.Count == 0)
            {
                throw new ArgumentNullException(nameof(armiesToAttackWith));
            }

            if (targetTile is null)
            {
                throw new ArgumentNullException(nameof(targetTile));
            }

            if (Game.Current.GameState != GameState.AttackingArmy)
            {
                throw new InvalidOperationException("Cannot attack without preparing for battle.");
            }

            if (!targetTile.CanAttackHere(armiesToAttackWith))
            {
                throw new ArgumentException("Target tile must have armies of another clan.");
            }

            if (Log.InformationEnabled)
                this.logger.LogInformation($"{ArmiesToString(armiesToAttackWith)} attacking {targetTile} once");

            // Attack!
            var attackingClan = armiesToAttackWith[0].Clan;
            var war = Game.Current.WarStrategy;
            var attackSucceeded = war.AttackOnce(armiesToAttackWith, targetTile);

            if (war.BattleContinues(GetHostileDefenders(targetTile, attackingClan), armiesToAttackWith))
            {
                // Battle continues
                result = attackSucceeded ? AttackResult.AttackerWinsRound : AttackResult.DefenderWinsRound;
            }
            else
            {
                // Battle is over
                Game.Current.Transition(GameState.CompletedBattle);
                if (attackSucceeded)
                {
                    result = AttackResult.AttackerWinsBattle;
                }
                else
                {
                    attackingFromTile.VisitingArmies = null;
                    Game.Current.Transition(GameState.Ready);
                    result = AttackResult.DefenderWinBattle;
                }
            }

            return result;
        }

        private static void MoveSelectedArmies(List<Army> armiesToMove, Tile targetTile)
        {
            Game.Current.Transition(GameState.MovingArmy);

            var movingArmies = armiesToMove.ToList();
            DetachMovingArmiesFromOriginTiles(movingArmies, targetTile);

            targetTile.AddVisitingArmies(movingArmies);
            targetTile.ClaimNearbyTowers(movingArmies);
            movingArmies.ForEach(a =>
            {
                a.NewAtGarrison = false;
                a.MovesRemaining -= Game.Current.MovementCoordinator.GetMovementCost(movingArmies, a, targetTile);
                if (a.MovesRemaining <= 0)
                {
                    a.MovesRemaining = 0;
                }
            });

            targetTile.VisitingArmies.Sort(new ByArmyViewingOrder());
        }

        private static void DetachMovingArmiesFromOriginTiles(List<Army> movingArmies, Tile targetTile)
        {
            foreach (var group in movingArmies
                         .Where(army => army.Tile != null && army.Tile != targetTile)
                         .GroupBy(army => army.Tile))
            {
                var originTile = group.Key;
                foreach (var army in group)
                {
                    // City-footprint stacks can be split between stationary and visiting lists.
                    // Detach per army so moving a mixed stack cannot leave stale tile references.
                    if (originTile.HasVisitingArmies() && originTile.VisitingArmies.Contains(army))
                    {
                        originTile.RemoveVisitingArmies(new List<Army> { army });
                    }

                    if (originTile.HasArmies() && originTile.Armies.Contains(army))
                    {
                        originTile.RemoveArmies(new List<Army> { army });
                    }
                }
            }
        }

        private static int CalculateDistance(List<Army> armies, IList<Tile> myPath)
        {
            return myPath.Skip(1).Sum(tile => Game.Current.MovementCoordinator.GetArmiesWithApplicableMoves(armies, tile)
                .Max(army => Game.Current.MovementCoordinator.GetMovementCost(armies, army, tile)));
        }

        private static List<Army> GetHostileDefenders(Tile targetTile, Clan attackingClan)
        {
            return targetTile.MusterArmy()
                .Where(army => army.Clan != attackingClan)
                .ToList();
        }

        private static string ArmiesToString(List<Army> armies)
        {
            return $"Armies[{armies.Count}:{armies[0]}]";
        }

        public ActionState CompleteBattle(List<Army> attackingArmies, Tile targetTile, bool attackerWon)
        {
            if (Game.Current.GameState != GameState.CompletedBattle)
            {
                if (!attackerWon && Game.Current.GameState == GameState.Ready)
                {
                    return ActionState.Succeeded;
                }

                throw new InvalidOperationException("Cannot complete the battle in this state: " +
                                                    Game.Current.GameState);
            }

            if (attackerWon)
            {
                // Attacker won                
                if (targetTile.HasCity())
                {
                    var player = attackingArmies[0].Player;
                    targetTile.City.CaptureAfterBattle(player);
                }

                var remainingAttackers = attackingArmies[0].Tile.VisitingArmies;
                MoveSelectedArmies(remainingAttackers, targetTile);
                Game.Current.Transition(GameState.SelectedArmy);
            }
            else
            {
                // Defender won                
                attackingArmies[0].Tile.VisitingArmies = null;
                Game.Current.Transition(GameState.Ready);
            }

            return ActionState.Succeeded;
        }
    }
}
