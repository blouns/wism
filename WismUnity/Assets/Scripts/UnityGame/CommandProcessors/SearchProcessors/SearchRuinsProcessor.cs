using Assets.Scripts.CommandProcessors.Cutscenes;
using Assets.Scripts.Managers;
using Assets.Scripts.UI;
using System;
using UnityEngine;
using Wism.Client.CommandProcessors;
using Wism.Client.Commands;
using Wism.Client.Commands.Locations;
using Wism.Client.Common;
using Wism.Client.Controllers;
using IWismLogger = Wism.Client.Common.IWismLogger;

namespace Assets.Scripts.CommandProcessors
{
    public class SearchRuinsProcessor : ICommandProcessor
    {
        private IWismLogger logger;
        private readonly UnityManager unityManager;
        private CutsceneStager stager;

        public SearchRuinsProcessor(IWismLoggerFactory loggerFactory, UnityManager unityGame)
        {
            if (loggerFactory is null)
            {
                throw new ArgumentNullException(nameof(loggerFactory));
            }

            this.logger = loggerFactory.CreateLogger();
            this.unityManager = unityGame ?? throw new ArgumentNullException(nameof(unityGame));
        }

        public bool CanExecute(ICommandAction command)
        {
            // Ruins and tombs are interchangable
            return command is SearchRuinsCommand;
        }

        public ActionState Execute(ICommandAction command)
        {
            var searchCommand = command as SearchRuinsCommand;
            var player = searchCommand.Player;

            if (!player.IsHuman)
            {
                // AI path: skip UI entirely
                var aiState = searchCommand.Execute();
                this.unityManager.GameManager.DeselectArmies();
                return aiState;
            }

            // Recheck queued work, but never reinterpret an executed search: success
            // exhausts the hero and failure may still have a death message to show.
            if (searchCommand.Result == ActionState.NotStarted)
            {
                var reason = RuinsSearchEligibility.UnavailableReason(searchCommand.Armies, searchCommand.Location);
                if (reason != null)
                {
                    var rejected = searchCommand.Execute();
                    if (this.stager != null)
                        this.unityManager.InputManager.KeyPressed -= this.stager.OnAnyKeyPressed;
                    this.stager = null;
                    this.unityManager.WorldTilemap.HideSearchIcon();
                    GameObject.FindGameObjectWithTag("YesNoBox").GetComponent<YesNoBox>().Clear();
                    this.unityManager.InputManager.SetInputMode(InputMode.Game);
                    this.unityManager.GameManager.DeselectArmies();
                    this.unityManager.NotifyUser(reason);
                    return rejected;
                }
            }

            // Human path: show UI
            if (this.stager == null)
            {
                this.stager = new CutsceneStagerFactory(this.unityManager)
                    .CreateRuinsStager(searchCommand);
                if (this.unityManager.InteractiveUI)
                {
                    this.unityManager.InputManager.SetInputMode(InputMode.WaitForKey);
                }
                this.unityManager.HideSelectedBox();
            }

            var result = this.stager.Action();

            if (result == ActionState.Failed ||
                result == ActionState.Succeeded)
            {
                this.unityManager.InputManager.SetInputMode(InputMode.Game);
                this.unityManager.GameManager.DeselectArmies();
                this.unityManager.InputManager.KeyPressed -= this.stager.OnAnyKeyPressed;
                this.stager = null;
            }

            return result;
        }
    }
}
