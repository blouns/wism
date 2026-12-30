using Assets.Scripts.Managers;
using Wism.Client.CommandProcessors;
using Wism.Client.Commands;
using Wism.Client.Commands.Armies;
using Wism.Client.Common;
using Wism.Client.Controllers;
using System.Linq;
using Wism.Client.Core;

namespace Assets.Scripts.CommandProcessors
{
    public class BattleProcessor : ICommandProcessor
    {
        private readonly IWismLogger logger;
        private readonly UnityManager unityGame;

        public BattleProcessor(IWismLoggerFactory loggerFactory, UnityManager unityGame)
        {
            if (loggerFactory is null)
            {
                throw new System.ArgumentNullException(nameof(loggerFactory));
            }

            this.logger = loggerFactory.CreateLogger();
            this.unityGame = unityGame ?? throw new System.ArgumentNullException(nameof(unityGame));
        }

        public bool CanExecute(ICommandAction command)
        {
            return command is AttackOnceCommand;
        }

        public ActionState Execute(ICommandAction command)
        {
            // Continue only a presentation initialized by the preparation processor.
            var presentedBattle = this.unityGame.WarPanel.gameObject.activeSelf;
            // Entering an empty hostile city also returns AttackerWinsBattle.
            // Check before execution: the last defender can die in this round.
            var attack = command as AttackOnceCommand;
            var contested = attack != null && attack.OriginalDefendingArmies.Any(
                army => !army.IsDead && army.Clan != attack.Player.Clan);
            ActionState result = command.Execute();
            // Defender wins return Failed; report the resolved battle, not the command status.
            if (contested &&
                (attack.LastAttackResult == AttackResult.AttackerWinsBattle ||
                 attack.LastAttackResult == AttackResult.DefenderWinBattle))
            {
                var target = World.Current.Map[attack.X, attack.Y];
                var attackers = attack.OriginalAttackingArmies;
                var defenders = attack.OriginalDefendingArmies;
                var defender = defenders.FirstOrDefault()?.Clan.ShortName ?? target.City?.Clan?.ShortName;
                UnityEngine.Debug.Log($"[BattleOutcome] turn={attack.Player.Turn} actor={attack.Player.Clan.ShortName} " +
                    $"command={attack.Id} defender={defender} target=({attack.X},{attack.Y}) city={target.City?.ShortName} " +
                    $"attackers={string.Join(",", attackers.Select(a => a.Id))} defenders={string.Join(",", defenders.Select(a => a.Id))} " +
                    $"dead={string.Join(",", attackers.Concat(defenders).Where(a => a.IsDead).Select(a => a.Id))} result={attack.LastAttackResult}");
            }

            if (presentedBattle)
            {
                this.unityGame.WarPanel.UpdateBattle();
            }

            return result;
        }
    }
}
