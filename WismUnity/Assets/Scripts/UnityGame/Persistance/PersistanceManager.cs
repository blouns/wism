using Assets.Scripts.Persistance.Entities;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using System;
using System.IO;
using UnityEngine;
using Wism.Client.Core;
using Wism.Client.Data;
using Wism.Client.Persistence;

namespace Assets.Scripts.Managers
{
    public static class PersistanceManager
    {
        private static UnityGameEntity snapshot;
        private static string saveDirectory;
        private static HumanTurnAutosave autosave;
        private static readonly AtomicSaveStore store = new AtomicSaveStore();

        public static RecoverySavePolicy SaveAuthorization { get; } = new RecoverySavePolicy();

        public static string SaveDirectory
        {
            get => saveDirectory ?? Application.persistentDataPath;
            set
            {
                var next = string.IsNullOrWhiteSpace(value) ? null : Path.GetFullPath(value);
                if (!string.Equals(saveDirectory, next, StringComparison.Ordinal))
                {
                    saveDirectory = next;
                    autosave = null;
                }
            }
        }

        public static void Save(string filename, string saveGameName, UnityManager unityGame)
        {
            if (string.IsNullOrWhiteSpace(filename))
            {
                throw new ArgumentException($"'{nameof(filename)}' cannot be null or whitespace", nameof(filename));
            }

            if (string.IsNullOrWhiteSpace(saveGameName))
            {
                throw new ArgumentException($"'{nameof(saveGameName)}' cannot be null or whitespace", nameof(saveGameName));
            }

            if (filename.IndexOfAny(new[] { '\\', '/', ':' }) >= 0 ||
                filename != filename.TrimEnd('.', ' ') ||
                Path.GetFileName(filename) != filename || Path.IsPathRooted(filename) ||
                string.Equals(filename, HumanTurnAutosave.Filename, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Manual saves require a non-reserved filename in the save directory.", nameof(filename));

            var inspection = Game.IsInitialized() && Game.Current.GameState == GameState.GameOver;
            var permit = inspection ? unityGame.AuthorizeInspectionSave() : SaveAuthorization.GetCurrentPermit();
            if (!inspection) RequireLivingHuman(permit);
            string path = Path.Combine(SaveDirectory, filename);
            new AuthorizedSaveStore(SaveAuthorization, store).Save(permit, path,
                () => SerializeSnapshot(saveGameName, unityGame));
            Debug.Log($"Saved game successfully to '{path}'.");
        }

        // The execution owner calls this after all human-turn startup work and
        // dialogs commit, immediately before enabling the first player order.
        public static bool SaveHumanTurnStart(UnityManager unityGame)
        {
            var permit = SaveAuthorization.GetCurrentPermit();
            var player = RequireLivingHuman(permit);
            return GetAutosave().SaveAtHumanTurnStart(permit, player.Turn, true,
                () => SerializeSnapshot($"Turn start: {permit.HumanId}, turn {player.Turn}", unityGame));
        }

        // A restored turn is not a new startup, even when it came from autosave.
        public static void SuppressRestoredHumanTurn()
        {
            var permit = SaveAuthorization.GetCurrentPermit();
            var player = RequireLivingHuman(permit);
            GetAutosave().SuppressRestoredTurn(permit, player.Turn);
        }

        public static UnityGameEntity ReadAutosaveEntities(bool previous, UnityManager unityGame)
        {
            return ReadTurnStart(GetAutosave().ReadGeneration(previous), unityGame);
        }

        internal static HumanTurnAutosave.Generation TurnStart(bool previous) =>
            GetAutosave().ReadGeneration(previous);

        internal static UnityGameEntity ReadTurnStart(HumanTurnAutosave.Generation entry, UnityManager unityGame)
        {
            var saved = DeserializeEntities(entry.SnapshotJson, unityGame);
            var game = saved.WismGameEntity;
            if (game?.Players == null || game.CurrentPlayerIndex < 0 || game.CurrentPlayerIndex >= game.Players.Length)
                throw new InvalidDataException("Missing turn-start player.");
            var player = game.Players[game.CurrentPlayerIndex];
            if (player == null || !player.IsHuman || player.IsDead || player.Turn != entry.Turn ||
                !string.Equals(player.ClanShortName, entry.HumanId, StringComparison.Ordinal))
                throw new InvalidDataException("The autosave does not match its turn-start record.");
            return saved;
        }

        private static HumanTurnAutosave GetAutosave()
        {
            return autosave ?? (autosave = new HumanTurnAutosave(SaveDirectory, SaveAuthorization, store));
        }

        private static Player RequireLivingHuman(RecoverySavePolicy.SavePermit permit)
        {
            SaveAuthorization.Require(permit);
            if (!Game.IsInitialized() || Game.Current.GameState == GameState.GameOver)
                throw new InvalidOperationException("A live campaign is required for a human turn.");
            var player = Game.Current.GetCurrentPlayer();
            if (!player.IsHuman || player.IsDead || player.Clan == null ||
                !string.Equals(player.Clan.ShortName, permit.HumanId, StringComparison.Ordinal))
                throw new InvalidOperationException("Safe Save requires the attested living human player.");
            return player;
        }

        private static string SerializeSnapshot(string saveGameName, UnityManager unityGame)
        {
            // Persist Unity game state
            var snapshot = new UnityGameEntity(saveGameName, unityGame);
            snapshot.SaveFormat = SaveFileFormat.CreateMetadata(Application.version);

            // Persist WISM game state
            snapshot.WismGameEntity = Game.Current.Snapshot();
            snapshot.WismGameEntity.ModKitSelection = snapshot.ModKitSelection;
            // The live core world is the validated identity; the presentation name only fills a legacy gap.
            snapshot.WorldName = SavedWorldIdentity.ForResave(snapshot.WismGameEntity.World.Name, snapshot.WorldName);
            snapshot.WismGameEntity.World.Name = snapshot.WorldName;

            var settings = new JsonSerializerSettings { ContractResolver = new DefaultContractResolver() };
            return SaveEnvelope.Seal(JsonConvert.SerializeObject(snapshot, settings), saveGameName);
        }

        /// <summary>
        /// Loads the last snapshot.
        /// </summary>
        /// <param name="unityGame">Current unity manager</param>
        internal static void LoadLastSnapshot(UnityManager unityGame)
        {
            var snapshot = GetLastSnapshot();
            unityGame.GetMainCamera().transform.position = new Vector3(
                snapshot.CameraPosition[0],
                snapshot.CameraPosition[1],
                snapshot.CameraPosition[2]);
            unityGame.LastCommandId = snapshot.LastCommandId;
            unityGame.ShowAiCombat = snapshot.ShowAiCombat;
            unityGame.SoundEnabled = snapshot.SoundEnabled;
            unityGame.RestorePendingPlayerControls(snapshot.PendingPlayerControls);
            unityGame.ObserveAiMovement = snapshot.ObserveAiMovement;
            unityGame.GetComponent<UnityGameFactory>().WorldName =
                SavedWorldIdentity.Resolve(snapshot.WorldName, snapshot.WismGameEntity?.World?.Name);
        }

        public static UnityGameEntity LoadEntities(string path, UnityManager unityGame)
        {
            snapshot = ReadEntities(path, unityGame);
            return snapshot;
        }

        // Preflight callers must not publish a snapshot until the save is accepted.
        internal static UnityGameEntity ReadEntities(string path, UnityManager unityGame)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException($"'{nameof(path)}' cannot be null or whitespace", nameof(path));
            }

            if (unityGame is null)
            {
                throw new ArgumentNullException(nameof(unityGame));
            }

            return ReadSlot(path);
        }

        // Only managed file and entity data. Unity objects and campaign state stay on the caller thread.
        internal static UnityGameEntity ReadSlot(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Choose a saved game.", nameof(path));
            if (!File.Exists(path)) throw new FileNotFoundException("The saved game could not be found.", path);
            return DecodeSlot(File.ReadAllText(path));
        }

        private static UnityGameEntity DeserializeEntities(string json, UnityManager unityGame)
        {
            if (unityGame is null) throw new ArgumentNullException(nameof(unityGame));
            return DecodeSlot(json);
        }

        private static UnityGameEntity DecodeSlot(string json)
        {
            var settings = new JsonSerializerSettings { ContractResolver = new DefaultContractResolver() };
            var document = SaveFileFormat.Read(json);
            var result = document.ToObject<UnityGameEntity>(JsonSerializer.Create(settings));
            ValidatePlayerControls(result);
            return result;
        }

        private static void ValidatePlayerControls(UnityGameEntity saved)
        {
            var choices = saved.PendingPlayerControls;
            if (choices == null || choices.Length == 0) return;
            if (saved.SaveFormat.SchemaVersion < 2 || choices.Length > (saved.WismGameEntity?.Players?.Length ?? 0))
                throw new SaveCompatibilityException("This save has invalid pending player controls.");
            var clans = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
            foreach (var choice in choices)
            {
                if (choice == null || string.IsNullOrWhiteSpace(choice.ClanName) || !clans.Add(choice.ClanName) ||
                    !choice.AiDifficulty.HasValue || !Enum.IsDefined(typeof(AiDifficultyTier), choice.AiDifficulty.Value) ||
                    !System.Array.Exists(saved.WismGameEntity.Players, player => player.ClanShortName == choice.ClanName && !player.IsDead))
                    throw new SaveCompatibilityException("This save has invalid pending player controls.");
            }
        }

        internal static void SetLastSnapshot(UnityGameEntity unityGameEntity)
        {
            snapshot = unityGameEntity;
        }

        public static UnityGameEntity GetLastSnapshot()
        {
            return snapshot;
        }
    }
}
