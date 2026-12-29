using Assets.Scripts.Managers;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using Wism.Client.Core;

namespace Assets.Scripts.UI
{
    public class InformationUpdate : MonoBehaviour
    {
        private const int NumberOfControls = 8;

        private readonly List<IInformationMapping> informationMappings = new List<IInformationMapping>();

        private UnityManager unityManager;
        private InputManager inputManager;
        private InputHandler inputHandler;
        private Tile contextTile;
        private Player contextPlayer;

        public void Awake()
        {
            Initialize();
        }

        private void Initialize()
        {
            this.unityManager = UnityUtilities.GameObjectHardFind("UnityManager")
                .GetComponent<UnityManager>();
            this.inputManager = this.unityManager
                .GetComponent<InputManager>();

            // Add in order of precendence            
            this.informationMappings.Add(new ArmyInformationMapping());
            this.informationMappings.Add(new CityInformationMapping());
            this.informationMappings.Add(new LocationInformationMapping());
            this.informationMappings.Add(new TerrainInformationMapping());
            this.informationMappings.Add(new PlayerInformationMapping());
        }

        /// <summary>
        /// Updates the Information Panel
        /// </summary>
        public void LateUpdate()
        {
            // A scene transfer may still expose the previous game's selection
            // until the new scene has created its own selection box.
            if (this.unityManager.AwaitingInitialLoad || !HasInitializedPlayers())
            {
                return;
            }

            if (this.inputHandler == null)
            {
                this.inputHandler = this.inputManager.InputHandler;
            }

            // The selected-army box is only redrawn in Game input mode; during an AI turn it
            // still sits where the human last selected or inspected, so it is not a valid source.
            if ((Game.Current.GameState == GameState.MovingArmy ||
                Game.Current.GameState == GameState.SelectedArmy) &&
                this.inputManager.GetInputMode() == InputMode.Game)
            {
                var gamePosition = this.unityManager.GetSelectedBoxGamePosition();
                this.inputHandler.SetCurrentTile(World.Current.Map[gamePosition.x, gamePosition.y]);
            }

            UpdateInformationPanel(CurrentContextTile());
        }

        // An inspected or selected tile belongs to the turn it was chosen in. When the current
        // player changes, a tile chosen earlier is dropped; one chosen in this turn, including a
        // deliberate inspection of another clan's city, is kept.
        private Tile CurrentContextTile()
        {
            var tile = this.inputHandler.GetCurrentTile();
            var player = Game.Current.GetCurrentPlayer();
            if (!ReferenceEquals(tile, this.contextTile))
            {
                this.contextTile = tile;
                this.contextPlayer = player;
            }
            else if (tile != null && !ReferenceEquals(this.contextPlayer, player))
            {
                this.inputHandler.SetCurrentTile(null);
                this.contextTile = null;
                this.contextPlayer = player;
                tile = null;
            }

            return tile;
        }

        private static bool HasInitializedPlayers()
        {
            return Game.IsInitialized() &&
                   Game.Current.Players != null &&
                   Game.Current.Players.Count > 0;
        }

        private void UpdateInformationPanel(Tile subject)
        {
            foreach (var mapping in this.informationMappings)
            {
                if (mapping.CanMapSubject(subject))
                {
                    for (int i = 0; i < NumberOfControls; i++)
                    {
                        string label;
                        string value;

                        // Get the correct panel based on game/command state

                        mapping.GetLabelValuePair(i, subject, out label, out value);

                        // Update each field from the map
                        var labelText = this.gameObject.transform.Find("Label" + (i + 1))
                            .GetComponent<Text>();
                        var valueText = this.gameObject.transform.Find("Value" + (i + 1))
                            .GetComponent<Text>();

                        labelText.text = label;
                        valueText.text = value;
                    }

                    break;
                }
            }
        }
    }
}
