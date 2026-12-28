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

        private static readonly object Gate = new object();
        private static readonly Stopwatch FlushClock = Stopwatch.StartNew();
        private static bool pending;
        private static volatile TraceLevel minimum = TraceLevel.Information;

        public static TraceLevel MinimumLevel
        {
            get => minimum;
            set => minimum = value;
        }

        public static bool InformationEnabled => minimum == TraceLevel.Information;

        static Log()
        {
            AppDomain.CurrentDomain.ProcessExit += (_, __) =>
            {
                try { Flush(); }
                catch (Exception ex) { Console.Error.WriteLine(ex.Message); }
            };
        }

        // Read-only installations and quiet sessions should not need a logs folder at startup.
        private static TextWriterTraceListener file;
        private static bool fileUnavailable;

        private static void EnsureFile()
        {
            if (file != null || fileUnavailable) return;
            try
            {
                Directory.CreateDirectory("logs");
                file = new TextWriterTraceListener(Path.Combine("logs", "wism_" + Guid.NewGuid() + ".log"));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                fileUnavailable = true;
                Console.Error.WriteLine("File logging unavailable: " + ex.Message);
            }
        }

        public static void WriteLine(TraceLevel level, string message, params object[] args)
        {
            WriteLineIf(level, message, args);
        }

        public static void WriteLineIf(TraceLevel level, string message, params object[] args)
        {
            if (level < minimum) return;
            WriteTrace(level, FormatMessage(message, args));
        }

        [Conditional("TRACE")]
        private static void WriteTrace(TraceLevel level, string message)
        {
            var line = $"{DateTime.Now.ToShortTimeString()}, {level}, \"{message}\"";
            lock (Gate)
            {
                EnsureFile();
                file?.WriteLine(line);
                if (!pending) FlushClock.Restart();
                pending = true;
                // Keep the host's listeners and AutoFlush policy intact. The default
                // listener can send every line to the OS even without a debugger.
                foreach (TraceListener listener in Trace.Listeners)
                    if (!(listener is DefaultTraceListener) || Debugger.IsAttached)
                        listener.WriteLine(line);
                if (level >= TraceLevel.Warning || Trace.AutoFlush || FlushClock.ElapsedMilliseconds >= 1000)
                    FlushPending();
            }
        }

        public static void FlushIfDue()
        {
            lock (Gate)
                if (pending && FlushClock.ElapsedMilliseconds >= 1000) FlushPending();
        }

        public static void Flush()
        {
            lock (Gate)
                if (pending) FlushPending();
        }

        private static void FlushPending()
        {
            file?.Flush();
            foreach (TraceListener listener in Trace.Listeners)
                if (!(listener is DefaultTraceListener) || Debugger.IsAttached)
                    listener.Flush();
            pending = false;
            FlushClock.Restart();
        }

        private static string FormatMessage(string message, object[] args)
        {
            if (message == null)
            {
                throw new ArgumentNullException(nameof(message));
            }

            // Already-rendered messages are literal, including braces in JSON/errors.
            return args == null || args.Length == 0 ? message : string.Format(message, args);
        }
    }
}
