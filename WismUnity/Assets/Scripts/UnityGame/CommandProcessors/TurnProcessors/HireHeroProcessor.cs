using Assets.Scripts.Managers;
using Assets.Scripts.UI;
using Wism.Client.CommandProcessors;
using Wism.Client.Commands;
using Wism.Client.Commands.Players;
using Wism.Client.Common;
using Wism.Client.Controllers;

namespace Assets.Scripts.CommandProcessors
{
    public class HireHeroProcessor : ICommandProcessor
    {
        private readonly IWismLogger logger;
        private readonly UnityManager unityGame;

        private readonly string enterHeroNameMsg = "Name of Hero:";

        private SolicitInput input;
        private string heroName;

        // Ally-notice hold, latched to one HireHeroCommand.
        private HireHeroCommand heldHire;
        private NotificationBox heldBox;
        private int heldVersion;
        private int heldFrame;
        private int acknowledgedFrame;
        private bool acknowledged;
        private float releaseAt;
        private ActionState heldResult;

        public HireHeroProcessor(IWismLoggerFactory loggerFactory, UnityManager unityGame)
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
            return command is HireHeroCommand;
        }

        public ActionState Execute(ICommandAction command)
        {
            var hire = (HireHeroCommand)command;
            var player = hire.Player;

            // A different command (load/reset, next turn) ends any earlier hold.
            if (this.heldHire != null && !ReferenceEquals(this.heldHire, hire))
            {
                // Only the stale owner's marker: a newer offer's marker stays.
                UI.HeroCityMarker.Clear(this.heldHire.RecruitHeroCommand);
                ReleaseHold();
            }

            // The core hire already ran: only the ally notice is still being presented.
            if (ReferenceEquals(this.heldHire, hire))
            {
                return ContinueHold(hire);
            }

            // Already completed (or cancelled after the core hire): never hire again.
            if (hire.Result != ActionState.NotStarted)
            {
                return hire.Result;
            }

            // No hero available; fail immediately
            if (hire.RecruitHeroCommand.Result != ActionState.Succeeded ||
                !hire.RecruitHeroCommand.HeroAccepted.HasValue ||
                !hire.RecruitHeroCommand.HeroAccepted.Value)
            {
                UI.HeroCityMarker.Clear(hire.RecruitHeroCommand);
                return ActionState.Failed;
            }

            // AI and headless paths skip UI entirely.
            if (!player.IsHuman || !this.unityGame.InteractiveUI)
            {                
                var aiState = hire.Execute();
                this.heroName = hire.HeroDisplayName;
                hire.Hero.DisplayName = this.heroName;
                CreateAnyAllies(hire);
                this.heroName = null;

                return aiState;
            }

            // Human path: handle naming dialog then actual hire
            if (this.heroName == null)
            {
                // Tell the UI to pop up your naming dialog
                unityGame.InputManager.SetInputMode(InputMode.UI);
                this.heroName = GetHeroName(hire);
                return ActionState.InProgress;
            }
            else
            {
                // Name’s been entered—actually hire (exactly once: the hold below never re-enters here)
                var humanState = hire.Execute();
                hire.Hero.DisplayName = this.heroName;
                var noticeVersion = CreateAnyAllies(hire);

                // Back to normal gameplay input
                unityGame.InputManager.SetInputMode(InputMode.Game);
                Reset();

                if (humanState == ActionState.Succeeded && noticeVersion.HasValue && BeginHold(hire, noticeVersion.Value))
                {
                    return ActionState.InProgress;
                }

                UI.HeroCityMarker.Clear(hire.RecruitHeroCommand);
                return humanState;
            }
        }

        /// <summary>
        /// Ends any ally-notice hold and the hero city marker (new game, load, reset). Leaves the
        /// notice text to the caller; the next command's processor owns input from here.
        /// </summary>
        public void CancelPresentation()
        {
            ReleaseHold();
            UI.HeroCityMarker.ClearAny();
        }

        // Hold the queue (production review/renewal come next) while the ally notice is shown,
        // using the StartTurnProcessor convention: WaitForKey + KeyPressed, plus elapsed time.
        private bool BeginHold(HireHeroCommand hire, int noticeVersion)
        {
            var box = FindNotificationBox();
            if (box == null || !box.IsShowing(noticeVersion))
            {
                return false;
            }

            this.heldHire = hire;
            this.heldResult = ActionState.Succeeded;
            this.heldBox = box;
            this.heldVersion = noticeVersion;
            this.heldFrame = UnityEngine.Time.frameCount;
            this.acknowledged = false;
            this.releaseAt = UnityEngine.Time.realtimeSinceStartup + NotificationBox.DefaultInterval;
            var input = this.unityGame.InputManager;
            input.SetInputMode(InputMode.WaitForKey);
            input.KeyPressed += Acknowledge;
            return true;
        }

        private ActionState ContinueHold(HireHeroCommand hire)
        {
            // Own notice still shown, not acknowledged and within its normal duration.
            if (this.heldBox != null && this.heldBox.IsShowing(this.heldVersion) &&
                !this.acknowledged && UnityEngine.Time.realtimeSinceStartup < this.releaseAt)
            {
                return ActionState.InProgress;
            }

            // Release only after the acknowledging frame, so the same key or click can never
            // reach the production dialog that the queue opens next.
            if (this.acknowledged && UnityEngine.Time.frameCount <= this.acknowledgedFrame)
            {
                return ActionState.InProgress;
            }

            // Only dismiss what is still ours: a foreign replacement keeps its text.
            if (this.heldBox != null && this.heldBox.IsShowing(this.heldVersion))
            {
                this.heldBox.ClearNotification();
            }

            var result = this.heldResult;
            ReleaseHold();
            this.unityGame.InputManager.SkipInput();
            this.unityGame.InputManager.SetInputMode(InputMode.Game);
            UI.HeroCityMarker.Clear(hire.RecruitHeroCommand);

            // Presentation never relabels the completed core hire.
            return result;
        }

        private void ReleaseHold()
        {
            var input = this.unityGame.InputManager;
            if (input != null) input.KeyPressed -= Acknowledge;
            this.heldHire = null;
            this.heldBox = null;
            this.acknowledged = false;
        }

        private void Acknowledge()
        {
            // The key/click that confirmed the hero's name cannot dismiss the new notice.
            if (UnityEngine.Time.frameCount > this.heldFrame && !this.acknowledged)
            {
                this.acknowledged = true;
                this.acknowledgedFrame = UnityEngine.Time.frameCount;
            }
        }

        private static NotificationBox FindNotificationBox()
        {
            var boxObject = UnityEngine.GameObject.FindGameObjectWithTag("NotificationBox");
            return boxObject != null ? boxObject.GetComponent<NotificationBox>() : null;
        }

        private void Reset()
        {
            this.input?.Clear();
            this.input = null;
            this.heroName = null;
        }

        // Returns the NotificationBox version of the ally notice when one was shown.
        private int? CreateAnyAllies(HireHeroCommand hireCommand)
        {
            var player = hireCommand.Player;
            var allies = hireCommand.HeroAllies;
            var tile = hireCommand.HeroTile;

            if (allies == null ||
                allies.Count == 0)
            {
                // No allies for you
                return null;
            }

            int? noticeVersion = null;
            if (this.unityGame.ShouldPresentFor(player))
            {
                this.unityGame.NotifyUser("{0}", AllyNotice(allies, this.heroName));
                var box = FindNotificationBox();
                if (box != null) noticeVersion = box.Version;
            }

            // Same queue point as before: command id and order are unchanged.
            this.unityGame.GameManager.ConscriptArmies(player, tile, allies);
            return noticeVersion;
        }


        // "A Demon offers to join Ada" / "2 Demons offer to join Ada"; mixed kinds stay neutral.
        public static string AllyNotice(System.Collections.Generic.IList<Wism.Client.Modules.Infos.ArmyInfo> allies, string heroName)
        {
            var first = allies[0];
            for (int i = 1; i < allies.Count; i++)
            {
                if (allies[i] == null || allies[i].ShortName != first.ShortName)
                    return allies.Count + " allies offer to join " + heroName;
            }

            return UI.AllyOfferText.JoinHero(allies.Count, first.ShortName, first.DisplayName, heroName);
        }

        /// <summary>
        /// Return the hero name from user input.
        /// </summary>
        /// <param name="command">Command object</param>
        /// <returns>Hero's name or null if waiting on user input</returns>
        private string GetHeroName(HireHeroCommand command)
        {
            string name = null;

            if (this.input == null)
            {
                this.input = UnityUtilities.GameObjectHardFind("SolicitInputPanel")
                    .GetComponent<SolicitInput>();
            }

            // Show input box to enter hero's name
            if (!this.input.IsInitialized() &&
                this.input.OkCancelResult == UI.OkCancel.None)
            {
                this.input.Initialize(this.enterHeroNameMsg, command.HeroDisplayName);
                this.input.Show();
            }

            // Wait for user input
            if (this.input.OkCancelResult == UI.OkCancel.Ok)
            {
                name = this.input.GetInputText();
            }

            return name;
        }
    }
}
