using System.Collections.Generic;
using Assets.Scripts.Managers;
using Assets.Scripts.UI;
using Wism.Client.Commands.Locations;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.MapObjects;

namespace Assets.Scripts.CommandProcessors
{
    public class SageFinalStage : LocationCutsceneStage
    {
        private sealed class Topic : MapObject
        {
            public Topic(string name, bool items) { DisplayName = name; Items = items; }
            public bool Items { get; }
            public override string ShortName => DisplayName;
        }

        private readonly Librarian librarian = new Librarian();
        private bool opened;
        private string[] answer;
        private int page;

        public SageFinalStage(SearchLocationCommand command) : base(command) { }

        protected override SceneResult ActionInternal()
        {
            bool success = Command.Result == ActionState.Succeeded;
            if (!InputManager.UnityManager.InteractiveUI)
                return success ? SceneResult.Success : SceneResult.Failure;

            if (!success)
            {
                Notify("You find nothing!  [Space]");
                if (!KeyPressed()) return SceneResult.Wait;
                ClearNotifications();
                return SceneResult.Failure;
            }

            if (answer != null) return ShowAnswer();

            var picker = InputManager.UnityManager.ItemPicker;
            if (!opened)
            {
                ClearNotifications();
                InputManager.SetInputMode(InputMode.UI);
                picker.Initialize(InputManager.UnityManager,
                    new List<MapObject> { new Topic("Magic items", true), new Topic("Locations", false) },
                    "Ask the Seer", "Choose", Location.DisplayName);
                opened = true;
                return SceneResult.Wait;
            }

            if (picker.IsInitialized()) return SceneResult.Wait;
            var choice = picker.GetSelectedItem();
            picker.Clear();
            if (choice == null) return SceneResult.Success;

            if (choice is Topic topic)
            {
                var choices = new List<MapObject>();
                bool items = topic.Items;
                if (items)
                {
                    // Keep the same artifact instances for the list and the lookup.
                    int count = librarian.GetAllArtifactNames().Length;
                    for (int i = 0; i < count; i++) choices.Add(librarian.GetArtifact(i, false));
                }
                else
                {
                    choices.AddRange(World.Current.GetLocations());
                }
                if (choices.Count > 0)
                {
                    choices.Sort((a, b) => string.CompareOrdinal(a.DisplayName, b.DisplayName));
                    picker.Initialize(InputManager.UnityManager, choices, topic.DisplayName, "Ask",
                        items ? Location.DisplayName : "");
                    return SceneResult.Wait;
                }
                answer = new[] { items ? "There are no magic items to reveal." : "There are no locations to reveal." };
            }
            else
            {
                answer = choice is Artifact artifact
                    ? librarian.GetSageArtifactKnowledge(artifact, false)
                    : librarian.GetSageLocationKnowledge((Location)choice);
            }
            Reset();
            return ShowAnswer();
        }

        private SceneResult ShowAnswer()
        {
            if (KeyPressed())
            {
                Reset();
                if (++page >= answer.Length)
                {
                    ClearNotifications();
                    return SceneResult.Success;
                }
            }
            Notify("{0}  [Space]", answer[page]);
            return SceneResult.Wait;
        }
    }
}
