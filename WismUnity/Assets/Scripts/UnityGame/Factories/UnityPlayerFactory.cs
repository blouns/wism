using Assets.Scripts.UnityGame.Persistance.Entities;
using System;
using Wism.Client.Data.Entities;
using Wism.Client.Modules;

namespace Assets.Scripts.UnityGame.Factories
{
    public class UnityPlayerFactory
    {
        public PlayerEntity[] CreatePlayers(UnityPlayerEntity[] unityPlayers)
        {
            if (unityPlayers is null)
            {
                throw new ArgumentNullException(nameof(unityPlayers));
            }
            if (unityPlayers.Length == 0)
            {
                throw new ArgumentException("Must have at least one player", nameof(unityPlayers));
            }
            PlayerEntity[] playerEntities = new PlayerEntity[unityPlayers.Length];
            for (int i = 0; i < unityPlayers.Length; i++)
            {
                playerEntities[i] = new PlayerEntity();

                // Verify the clan exists
                var clan = ModFactory.FindClanInfo(unityPlayers[i].ClanName);
                if (clan == null)
                {
                    throw new ArgumentException("Clan not found: " + playerEntities[i].ClanShortName);
                }
                // Only seed new Classic campaigns. Loading a save restores the player's own treasury.
                if (ModKit.UnityModKitRuntimeSelection.CurrentSelection?.ModRootId == ModKit.UnityModKitSelection.ClassicId)
                    playerEntities[i].Gold = clan.StartingGold;
                playerEntities[i].ClanShortName = unityPlayers[i].ClanName;
                playerEntities[i].IsHuman = unityPlayers[i].IsHuman;
                playerEntities[i].AiDifficulty = unityPlayers[i].AiDifficulty;
            }

            return playerEntities;
        }
    }
}
