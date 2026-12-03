using Assets.Scripts.Managers;
using System;
using Wism.Client.CommandProcessors;
using Wism.Client.Commands;
using Wism.Client.Common;
using Wism.Client.Core;
using Wism.Client.Controllers;
using Wism.Client.Commands.Armies;

namespace Assets.Scripts.CommandProcessors
{
    class CompleteBattleProcessor : ICommandProcessor
    {
        private readonly IWismLogger logger;
        private readonly UnityManager unityGame;
        private readonly InputManager inputManager;

        public CompleteBattleProcessor(IWismLoggerFactory loggerFactory, UnityManager unityGame)
        {
            if (loggerFactory is null)
            {
                throw new System.ArgumentNullException(nameof(loggerFactory));
            }

            this.logger = loggerFactory.CreateLogger();
            this.unityGame = unityGame ?? throw new ArgumentNullException(nameof(unityGame));
            this.inputManager = this.unityGame.GetComponent<InputManager>();
        }

        public bool CanExecute(ICommandAction command)
        {
            return command is CompleteBattleCommand;
        }

        public ActionState Execute(ICommandAction command)
        {
            unityGame.SetTime(unityGame.GameManager.StandardTime);

            var completeBattle = (CompleteBattleCommand)command;
            var attackCommand = completeBattle.AttackCommand;
            var isHuman = attackCommand.Player.IsHuman;
            var presentedBattle = unityGame.WarPanel.gameObject.activeSelf;
            var defender = BattlePresentation.ResolveDefendingPlayer(completeBattle.TargetTile, attackCommand.OriginalDefendingArmies);

            if (presentedBattle)
            {
                unityGame.WarPanel.Teardown();
                HideWarScene();
            }

            var cityOwnerBeforeCompletion = completeBattle.TargetTile.City?.Player;
            var completeResult = command.Execute();

            if (attackCommand.Result == ActionState.Failed || completeResult == ActionState.Failed)
            {
                inputManager.InputHandler.DeselectObject();
            }
            else if (attackCommand.Result == ActionState.Succeeded && completeResult == ActionState.Succeeded && isHuman)
            {
                OpenProductionPanelIfClaimingCity(attackCommand,
                    cityOwnerBeforeCompletion != attackCommand.Player);
            }

            if (BattlePresentation.ShouldPresent(unityGame, attackCommand.Player, defender))
            {
                if (attackCommand.LastAttackResult == AttackResult.AttackerWinsBattle && completeResult == ActionState.Succeeded)
                    ShowOutcome(attackCommand.Player, defender);
                else if (attackCommand.LastAttackResult == AttackResult.DefenderWinBattle)
                    ShowOutcome(defender, attackCommand.Player);
            }

            // If we didn’t just switch into UI for production, set the next mode
            if (unityGame.InputManager.GetInputMode() != InputMode.UI)
            {
                unityGame.InputManager.SetInputMode(isHuman
                    ? InputMode.Game
                    : InputMode.AITurn);
            }

            return completeResult;
        }

        private void ShowOutcome(Player winner, Player loser)
        {
            if (winner.IsHuman)
                unityGame.NotifyUser("You are victorious!");
            else if (loser.IsHuman)
                unityGame.NotifyUser("You have been defeated.");
            else
                unityGame.NotifyUser("{0} won the battle.", winner.Clan.DisplayName);
        }

        private void OpenProductionPanelIfClaimingCity(AttackOnceCommand attackCommand, bool changedOwner)
        {
            var tile = World.Current.Map[attackCommand.X, attackCommand.Y];
            if (tile.HasCity())
            {
                var selection = changedOwner && tile.City.Player == attackCommand.Player
                    ? Assets.Scripts.UI.CaptureProductionSelection.TryCreate(
                        tile.City, attackCommand.OriginalAttackingArmies)
                    : null;
                if (selection == null)
                    this.unityGame.InputManager.InputHandler.DeselectObject();
                this.unityGame.SetCaptureProductionMode(ProductionMode.SelectCity, selection);
                this.unityGame.ShowCapturedCityProductionPanel(tile.City, selection);
                this.unityGame.InputManager.SetInputMode(InputMode.UI);
            }
        }

        private void HideWarScene()
        {
            var warGO = UnityUtilities.GameObjectHardFind("War!");
            warGO.SetActive(false);
        }
    }
}
