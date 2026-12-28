using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.UI;
using Wism.Client.Common;
using IWismLogger = Wism.Client.Common.IWismLogger;

namespace Assets.Scripts.Managers
{
    public class DebugManager : MonoBehaviour
    {
        private const int maxLines = 50;
        private IWismLogger logger;
        private Text debugText;
        private string lastMessage;
        private bool debug;
        private bool logDirty = true;
        private readonly List<string> logLines = new List<string>();
        private readonly StringBuilder logBuilder = new StringBuilder();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void ConfigureLogging()
        {
            var args = System.Environment.GetCommandLineArgs();
            var detailed = Debug.isDebugBuild || Application.isEditor ||
                System.Array.IndexOf(args, "-wism-profile") >= 0 ||
                System.Array.IndexOf(args, "-wism-log-info") >= 0;
            Log.MinimumLevel = detailed ? Log.TraceLevel.Information : Log.TraceLevel.Warning;
            Application.quitting -= Log.Flush;
            Application.quitting += Log.Flush;
        }

        public void LateUpdate()
        {
            Log.FlushIfDue();
            if (this.debugText != null)
            {
                this.debugText.gameObject.SetActive(IsDebugOn());
            }

            if (IsDebugOn() && this.logDirty)
            {
                ShowLog();
            }
        }

        private void ShowLog()
        {
            this.logBuilder.Clear();
            foreach (var line in this.logLines)
            {
                this.logBuilder.AppendLine(line);
            }
            this.debugText.text = this.logBuilder.ToString();
            this.logDirty = false;
        }

        public void Initialize(IWismLoggerFactory loggerFactory)
        {
            if (loggerFactory is null)
            {
                throw new System.ArgumentNullException(nameof(loggerFactory));
            }

            this.logger = loggerFactory.CreateLogger();
            // Unity already sends Debug.Log* to the player log.
            if (this.logger is WismLogger builtIn) builtIn.EchoToConsole = false;
            this.debugText = UnityUtilities.GameObjectHardFind("DebugText")
                .GetComponent<Text>();
            this.logDirty = true;
        }

        public void LogInformation(string message, params object[] args)
        {
            if (!Log.InformationEnabled) return;
            string logMessage = FormatMessage(message, args);
            Debug.Log(logMessage);
            this.logger.LogInformation(logMessage);

            AddLogLine(logMessage);
        }

        public void LogError(string message, params object[] args)
        {
            string logMessage = FormatMessage(message, args);
            Debug.LogError(logMessage);
            this.logger.LogError(logMessage);

            AddLogLine(logMessage);
        }

        public void LogWarning(string message, params object[] args)
        {
            string logMessage = FormatMessage(message, args);
            Debug.LogWarning(logMessage);
            this.logger.LogWarning(logMessage);

            AddLogLine(logMessage);
        }

        private static string FormatMessage(string message, object[] args)
        {
            if (message != null && args != null && args.Length == 0)
            {
                return message;
            }

            return string.Format(message, args);
        }

        private void AddLogLine(string logMessage)
        {
            if (logMessage != this.lastMessage) // Skip repeats
            {
                this.logLines.Insert(0, logMessage);
                if (this.logLines.Count > maxLines)
                {
                    this.logLines.RemoveAt(maxLines);
                }

                this.lastMessage = logMessage;
                this.logDirty = true;
            }
        }

        public void ToggleDebug()
        {
            this.debug = !this.debug;
            this.logDirty = true;

            if (!this.debug)
            {
                this.debugText.text = "";
            }
        }

        public bool IsDebugOn()
        {
            return (this.debugText != null && this.debug);
        }
    }
}
