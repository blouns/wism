using System;

namespace Wism.Client.Common
{
    public class WismLogger : IWismLogger
    {
        public bool EchoToConsole { get; set; } = true;

        public void LogError(string message)
        {
            if (Log.MinimumLevel > Log.TraceLevel.Error) return;
            Log.WriteLine(Log.TraceLevel.Error, message);
            if (EchoToConsole) Console.WriteLine($"[{Log.TraceLevel.Error}] {message}");
        }

        public void LogWarning(string message)
        {
            if (Log.MinimumLevel > Log.TraceLevel.Warning) return;
            Log.WriteLine(Log.TraceLevel.Warning, message);
            if (EchoToConsole) Console.WriteLine($"[{Log.TraceLevel.Warning}] {message}");
        }

        public void LogInformation(string message)
        {
            if (!Log.InformationEnabled) return;
            using (Wism.Client.Diagnostics.PerformanceProbe.Measure("logging"))
            {
                Log.WriteLine(Log.TraceLevel.Information, message);
                if (EchoToConsole) Console.WriteLine($"[{Log.TraceLevel.Information}] {message}");
            }
        }
    }
}
