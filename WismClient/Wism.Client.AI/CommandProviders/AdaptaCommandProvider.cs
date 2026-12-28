using System;
using System.Collections.Generic;
using Wism.Client.AI.Framework;
using Wism.Client.CommandProviders;
using Wism.Client.Commands;
using Wism.Client.Commands.Players;
using Wism.Client.Common;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.MapObjects;

namespace Wism.Client.AI.CommandProviders
{
    public class AdaptaCommandProvider : ICommandProvider
    {
        private readonly AiController aiController;
        private readonly ControllerProvider controllerProvider;
        private readonly IWismLogger logger;
        private readonly CommandController commandController;
        private readonly GameController gameController;
        private readonly List<ICommandAction> bufferedCommands = new List<ICommandAction>();

        public AdaptaCommandProvider(
                        IWismLogger logger,
                        AiController aiController,                        
                        ControllerProvider controllerProvider)
        {
            this.aiController = aiController ?? throw new ArgumentNullException(nameof(aiController));
            this.controllerProvider = controllerProvider ?? throw new ArgumentNullException(nameof(controllerProvider));
            this.logger = logger ?? throw new ArgumentNullException(nameof(logger));
            this.commandController = controllerProvider.CommandController;
            this.gameController = controllerProvider.GameController;
        }

        public void GenerateCommands()
        {
            if (BeginPlan()) Publish(aiController.ExecuteTurnAndReturnCommands(World.Current));
        }

        /// <summary>
        /// Advance on the game thread while the board is unchanged. Dispose before a load
        /// or external command. No command becomes visible until the last step completes.
        /// </summary>
        public IEnumerator<bool> GenerateCommandSteps()
        {
            if (!BeginPlan()) yield break;
            var game = Game.Current;
            var player = game.GetCurrentPlayer();
            var turn = player.Turn;
            var commands = new List<ICommandAction>();
            using (var plan = aiController.PlanSteps(World.Current, commands, true).GetEnumerator())
            {
                while (true)
                {
                    // Never keep thread-local combat caches installed across frames.
                    using (Wism.Client.AI.Services.CombatEstimator.BeginDecision())
                    {
                        if (!plan.MoveNext()) break;
                    }
                    yield return true;
                    if (Game.Current != game || game.GameState == GameState.GameOver ||
                        game.GetCurrentPlayer() != player || player.Turn != turn)
                        yield break;
                }
            }
            Publish(commands);
        }

        private bool BeginPlan()
        {
            bufferedCommands.Clear();
            if (Game.Current.GameState == GameState.GameOver)
                return false;
            logger.LogInformation("AdaptaCommandProvider: Generating AI commands.");
            return true;
        }

        private void Publish(List<ICommandAction> commands)
        {
            if (commands != null && commands.Count > 0)
            {
                foreach (var command in commands)
                {
                    bufferedCommands.Add(command);
                    commandController.AddCommand((Command)command);
                }

                if (Log.InformationEnabled)
                    logger.LogInformation($"[Adapta] Queued {commands.Count} command(s).");
            }
            else
            {
                var endTurn = new EndTurnCommand(gameController, Game.Current.GetCurrentPlayer());
                bufferedCommands.Add(endTurn);
                commandController.AddCommand(endTurn);
                logger.LogInformation("[Adapta] No tactical commands. Queued EndTurnCommand.");
            }
        }

        public List<ICommandAction> GetBufferedCommands()
        {
            return bufferedCommands;
        }

        public IReadOnlyList<AiDecisionTrace> LastDecisionTraces => aiController.LastDecisionTraces;
    }
}
