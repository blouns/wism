using System;
using System.Collections.Generic;
using System.Linq;
using Assets.Scripts.Common;
using Assets.Scripts.Managers;
using Assets.Scripts.UI;
using UnityEngine;
using Wism.Client.CommandProcessors;
using Wism.Client.Commands;
using Wism.Client.Commands.Players;
using Wism.Client.Common;
using Wism.Client.Controllers;
using Wism.Client.Core;

namespace Assets.Scripts.CommandProcessors
{
    public class EndTurnProcessor : ICommandProcessor
    {
        private readonly UnityManager unityGame;
        private readonly Queue<EliminationNotice> notices = new Queue<EliminationNotice>();
        private Game presentationGame;
        private NotificationBox notification;
        private InputManager noticeInput;
        private int noticeVersion;
        private bool waitForAcknowledgment;
        private bool acknowledged;
        private float dismissAt;
        private EliminationNotice currentNotice;
        private InputManager.AnyKeyPressed acknowledgment;

        private sealed class EliminationNotice
        {
            internal string Text;
            internal bool WaitForAcknowledgment;
        }

        public EndTurnProcessor(IWismLoggerFactory loggerFactory, UnityManager unityGame)
        {
            if (loggerFactory == null) throw new ArgumentNullException(nameof(loggerFactory));
            this.unityGame = unityGame ?? throw new ArgumentNullException(nameof(unityGame));
        }

        public bool CanExecute(ICommandAction command) => command is EndTurnCommand;

        internal bool HasPendingEliminationPresentation => this.presentationGame != null;

        public ActionState Execute(ICommandAction command)
        {
            var endTurn = (EndTurnCommand)command;
            if (endTurn.Result == ActionState.NotStarted)
            {
                if (this.presentationGame != null)
                    throw new InvalidOperationException("Elimination presentation must finish before another turn ends.");
                var game = Game.Current;
                var living = game.Players.Where(player => !player.IsDead).ToArray();
                var armyIds = living.ToDictionary(player => player,
                    player => player.GetArmies().Select(army => army.Id).ToArray());
                this.unityGame.ClearInfoPanel();
                var result = endTurn.Execute();
                if (result != ActionState.Succeeded) return result;
                // Elimination removes models before rendering, including withdrawn living heroes.
                this.unityGame.GetComponent<ArmyManager>().RemoveEliminatedArmyVisuals(
                    living.Where(player => player.IsDead && player.Clan.ShortName != "Neutral")
                        .SelectMany(player => armyIds[player]));
                BeginEliminationPresentation(game, living);
            }
            else if (endTurn.Result != ActionState.Succeeded)
            {
                return endTurn.Result;
            }

            // Complete the core command once. Presentation is serviced outside DoTasks,
            // since a terminal core result correctly forbids replaying EndTurn.
            return HandleOfferOfPeace(endTurn);
        }

        private void BeginEliminationPresentation(Game game, Player[] previouslyLiving)
        {
            if (!this.unityGame.InteractiveUI) return;
            var eliminated = previouslyLiving.Where(player => player.IsDead).ToArray();
            if (eliminated.Length == 0) return;
            foreach (var player in eliminated)
                this.notices.Enqueue(new EliminationNotice {
                    Text = $"Wretched {TextUtilities.CleanupName(player.Clan.DisplayName)}, for you the war is over...",
                    WaitForAcknowledgment = player.IsHuman
                });

            if (previouslyLiving.Any(player => player.IsHuman) &&
                !game.Players.Any(player => player.IsHuman && !player.IsDead))
            {
                foreach (var text in new[] {
                    "As no further human resistance is possible...",
                    game.GameState == GameState.GameOver ? "The war is over." : "The war will continue without you...",
                    game.GameState == GameState.GameOver
                        ? "You may now inspect the realm and visit the sites of your old battles."
                        : "You may visit the sites of your old battles."
                })
                    this.notices.Enqueue(new EliminationNotice { Text = text, WaitForAcknowledgment = true });
            }

            this.presentationGame = game;
            this.notification = UnityUtilities.GameObjectHardFind("NotificationBox").GetComponent<NotificationBox>();
            this.noticeInput = this.unityGame.InputManager;
            ShowNextNotice();
        }

        // Returns true for the entire final-acknowledgment tick as well: an input that
        // dismisses a notice must not also start AI work or reach the next human's map.
        internal bool AdvanceEliminationPresentation()
        {
            if (this.presentationGame == null) return false;
            if (!Game.IsInitialized() || !ReferenceEquals(this.presentationGame, Game.Current))
            {
                CancelPresentation();
                return false;
            }
            if (!this.unityGame.InteractiveUI)
            {
                FinishPresentation();
                return true;
            }
            if (this.notification == null)
                this.notification = UnityUtilities.GameObjectHardFind("NotificationBox").GetComponent<NotificationBox>();
            if (!this.notification.IsShowing(this.noticeVersion))
            {
                // An unrelated notice may replace ours. Restore the same page, with a
                // fresh token/acknowledgment, without replaying the completed command.
                ClearOwnedNotice(false);
                this.noticeInput.SkipInput();
                ShowCurrentNotice();
                return true;
            }
            if (this.waitForAcknowledgment ? !this.acknowledged : Time.realtimeSinceStartup < this.dismissAt)
                return true;

            ClearOwnedNotice();
            this.noticeInput.SkipInput();
            if (this.notices.Count > 0) ShowNextNotice();
            else FinishPresentation();
            return true;
        }

        private void ShowNextNotice()
        {
            this.currentNotice = this.notices.Dequeue();
            ShowCurrentNotice();
        }

        private void ShowCurrentNotice()
        {
            var notice = this.currentNotice;
            this.waitForAcknowledgment = notice.WaitForAcknowledgment;
            this.acknowledged = false;
            this.dismissAt = Time.realtimeSinceStartup + NotificationBox.DefaultInterval;
            this.noticeInput.SetInputMode(this.waitForAcknowledgment ? InputMode.WaitForKey : InputMode.UI);
            this.notification.Notify(notice.Text, double.PositiveInfinity);
            this.noticeVersion = this.notification.Version;
            if (this.waitForAcknowledgment)
            {
                var owner = this.presentationGame;
                var version = this.noticeVersion;
                this.acknowledgment = () => {
                    if (Game.IsInitialized() && ReferenceEquals(owner, Game.Current) &&
                        ReferenceEquals(owner, this.presentationGame) && this.noticeVersion == version &&
                        this.notification != null && this.notification.IsShowing(version))
                        this.acknowledged = true;
                };
                this.noticeInput.KeyPressed += this.acknowledgment;
            }
        }

        private void ClearOwnedNotice(bool clearNotification = true)
        {
            if (this.noticeInput != null && this.acknowledgment != null)
                this.noticeInput.KeyPressed -= this.acknowledgment;
            this.acknowledgment = null;
            if (clearNotification && this.notification != null && this.notification.IsShowing(this.noticeVersion))
                this.notification.ClearNotification();
        }

        private void FinishPresentation()
        {
            var input = this.noticeInput;
            var game = this.presentationGame;
            CancelPresentation();
            if (input == null || !Game.IsInitialized() || !ReferenceEquals(game, Game.Current)) return;
            input.SkipInput();
            input.SetInputMode(game.GameState == GameState.GameOver || game.GetCurrentPlayer().IsHuman
                ? InputMode.Game : InputMode.AITurn);
        }

        internal void CancelPresentation(bool clearNotification = true)
        {
            ClearOwnedNotice(clearNotification);
            this.notices.Clear();
            this.presentationGame = null;
            this.notification = null;
            this.noticeInput = null;
            this.waitForAcknowledgment = false;
            this.acknowledged = false;
            this.currentNotice = null;
        }

        private ActionState HandleOfferOfPeace(EndTurnCommand command)
        {
            if (!ShouldOfferPeace(command)) return ActionState.Succeeded;
            var offer = VictoryEvaluator.EvaluateClassicSurrender(
                World.Current, Game.Current.Players, command.Player.Turn);
            if (offer.SurrenderEligible) Game.Current.SetVictoryOutcome(offer);
            return ActionState.Succeeded;
        }

        private static bool ShouldOfferPeace(EndTurnCommand command)
        {
            if (command.Player == null || !command.Player.IsHuman || command.Player.IsDead ||
                Game.Current.GameState == GameState.GameOver) return false;
            var outcome = Game.Current.VictoryOutcome;
            return outcome == null || outcome.OutcomeKind == VictoryOutcomeKind.None;
        }
    }
}
