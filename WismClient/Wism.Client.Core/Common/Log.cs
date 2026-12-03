using System;
using System.Diagnostics;
using System.IO;

namespace Wism.Client.Common
{
    public static class Log
    {
        public enum TraceLevel
        {
            Information = 0,
            Warning,
            Error,
            Critical
        }

        private static readonly string logFile = Path.Combine("logs", "wism_" + Guid.NewGuid() + ".log");

        static Log()
        {
            var logDir = Path.GetDirectoryName(logFile);
            if (!Directory.Exists(logDir))
            {
                Directory.CreateDirectory(logDir);
            }

            Trace.Listeners.Add(new TextWriterTraceListener(logFile));
            Trace.AutoFlush = true;
        }


        public static void WriteLine(TraceLevel level, string message, params object[] args)
        {
            WriteLineIf(level, message, args);
        }

        public static void WriteLineIf(TraceLevel level, string message, params object[] args)
        {
            // Log always for now
            Trace.WriteLine(
                string.Format("{0}, {1}, \"{2}\"",
                    DateTime.Now.ToShortTimeString(),
                    level.ToString(),
                    FormatMessage(message, args)));
        }

        private static string FormatMessage(string message, object[] args)
        {
            if (message == null)
            {
                throw new ArgumentNullException(nameof(message));
            }

            // Keep this inside Trace.WriteLine's conditional call: no work when TRACE is absent.
            // Already-rendered messages are literal, including braces in JSON/errors.
            return args == null || args.Length == 0 ? message : string.Format(message, args);
        }
    }
}
