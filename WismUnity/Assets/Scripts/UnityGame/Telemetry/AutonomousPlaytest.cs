using System;
using System.Collections;
using System.Globalization;
using System.Linq;
using Assets.Scripts.Managers;
using Assets.Scripts.UnityGame.Persistance.Entities;
using UnityEngine;
using UnityEngine.SceneManagement;
using Wism.Client.Core;

namespace Assets.Scripts.Telemetry
{
    public sealed class AutonomousPlaytest : MonoBehaviour
    {
        private int durationSeconds = 7200;
        private double started, deadline, nextProgress;
        private bool initialProgressLogged;
        private readonly AutoplayFrameGapSummary frameGaps = new AutoplayFrameGapSummary();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            var args = Environment.GetCommandLineArgs();
            if (!args.Contains("-wism-autoplay")) return;
            int seconds;
            try
            {
                seconds = ParseDurationSeconds(args);
            }
            catch (ArgumentException ex)
            {
                Debug.LogError("Autonomous playtest configuration rejected: " + ex.Message);
                Application.Quit(2);
                return;
            }
            // Validate first: invalid options must not create a default two-hour run.
            new GameObject("Autonomous playtest").AddComponent<AutonomousPlaytest>().durationSeconds = seconds;
        }

        public static int ParseDurationSeconds(string[] args)
        {
            if (args == null) throw new ArgumentNullException(nameof(args));
            const string option = "-wism-autoplay-seconds";
            var index = -1;
            for (var i = 0; i < args.Length; i++)
            {
                if (!string.Equals(args[i], option, StringComparison.Ordinal)) continue;
                if (index >= 0) throw new ArgumentException("Duplicate " + option + ".", nameof(args));
                index = i;
            }
            if (index < 0) return 7200;
            if (index + 1 >= args.Length ||
                !int.TryParse(args[index + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) ||
                seconds < 60 || seconds > 7200)
                throw new ArgumentException(option + " requires an integer from 60 through 7200.", nameof(args));
            return seconds;
        }

        public static UnityNewGameEntity Settings()
        {
            return new UnityNewGameEntity {
                WorldName = "Illuria", IsNewGame = true, InteractiveUI = true,
                RandomSeed = 1990, RandomStartLocations = false,
                ShowAiCombat = false, ObserveAiMovement = true,
                Players = new[] { "Sirians", "StormGiants", "GreyDwarves", "OrcsOfKor",
                    "Elvallie", "HorseLords", "Selentines", "LordBane" }
                    .Select(clan => new UnityPlayerEntity { ClanName = clan, IsHuman = false,
                        AiDifficulty = AiDifficultyTier.Lord }).ToArray()
            };
        }

        private IEnumerator Start()
        {
            DontDestroyOnLoad(gameObject);
            Application.runInBackground = true;
            AudioListener.pause = true;
            AudioListener.volume = 0f;
            // Unload the splash coroutine before it can navigate back to setup.
            yield return null;
            UnityManager.SetNewGameSettings(Settings());
            SceneManager.LoadScene("Illuria");
            started = Time.realtimeSinceStartupAsDouble;
            deadline = started + durationSeconds;
            nextProgress = started + 60;
            Debug.Log("Autonomous playtest started: Illuria, eight AI clans, Lord difficulty, seed 1990, " +
                durationSeconds.ToString(CultureInfo.InvariantCulture) + "-second limit.");
        }

        private void Update()
        {
            if (deadline <= 0) return;
            var now = Time.realtimeSinceStartupAsDouble;
            frameGaps.ObserveElapsed(now - started);
            if (!initialProgressLogged && Game.IsInitialized() && World.Current.Name == "Illuria")
            {
                LogProgress("initial", now);
                initialProgressLogged = true;
            }
            if (now >= deadline)
            {
                LogProgress("final", now);
                Debug.Log("Autonomous playtest deadline reached. Exiting normally.");
                deadline = 0;
                Application.Quit(0);
                return;
            }
            if (now >= nextProgress)
            {
                LogProgress("minute", now);
                nextProgress = now + 60;
            }
        }

        private void LogProgress(string phase, double now)
        {
            var ready = Game.IsInitialized() && World.Current.Name == "Illuria";
            var state = ready ? Game.Current.GameState.ToString() : "Uninitialized";
            var turns = ready ? string.Join(",", Game.Current.Players.Select(player =>
                player.Clan.ShortName + ":" + player.Turn.ToString(CultureInfo.InvariantCulture))) : "none";
            Debug.Log("Autonomous playtest progress: phase=" + phase +
                " elapsedSeconds=" + (now - started).ToString("F3", CultureInfo.InvariantCulture) +
                " state=" + state + " turns=" + turns +
                (phase == "minute" || phase == "final" ? frameGaps.ToLogSuffix() : string.Empty));
        }
    }
}
