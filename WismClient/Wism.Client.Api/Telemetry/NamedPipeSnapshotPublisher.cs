using System;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Wism.Client.Common;
using Wism.Companion.Shared.Events;

namespace Wism.Client.Api.Telemetry
{
    /// <summary>
    /// Best-effort map stream. The game thread owns the snapshot and its serialization.
    /// Only immutable bytes cross to the worker. Never queue maps behind a slow viewer.
    /// </summary>
    public sealed class NamedPipeSnapshotPublisher : ITelemetryPublisher, IDisposable
    {
        private readonly IWismLogger logger;
        private readonly TelemetryContext context;
        private readonly string pipeName;
        private readonly object gate = new object();
        private NamedPipeClientStream client;
        private long nextAttempt;
        private bool busy, disposed, joined, warned;

        public NamedPipeSnapshotPublisher(IWismLoggerFactory factory, TelemetryContext context,
            string pipeName = "wism-commands")
        {
            logger = (factory ?? throw new ArgumentNullException(nameof(factory))).CreateLogger();
            this.context = context;
            this.pipeName = pipeName ?? throw new ArgumentNullException(nameof(pipeName));
        }

        // Poll even when idle so a new viewer can get the current position before the next move.
        public bool Poll(bool consumeJoin = false)
        {
            lock (gate)
            {
                if (disposed || busy) return false;
                if (client != null)
                {
                    if (!consumeJoin) return true;
                    var request = joined;
                    joined = false;
                    return request;
                }
                if (Stopwatch.GetTimestamp() >= nextAttempt)
                {
                    busy = true;
                    _ = Task.Run(Connect);
                }
                return false;
            }
        }

        private void Connect()
        {
            NamedPipeClientStream candidate = null;
            try
            {
                candidate = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.Asynchronous);
                candidate.Connect(200);
                lock (gate)
                {
                    if (disposed) return;
                    client = candidate;
                    candidate = null;
                    joined = true;
                    busy = false;
                    warned = false;
                }
            }
            catch (Exception ex) { Disconnect(ex); }
            finally { candidate?.Dispose(); }
        }

        public void Publish(object payload)
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            if (!(payload is MapSnapshot snapshot)) return;
            NamedPipeClientStream destination;
            lock (gate)
            {
                if (disposed || busy || client == null) return;
                destination = client;
                busy = true;
                joined = false;
            }
            try
            {
                if (snapshot.Telemetry == null) snapshot.Telemetry = context;
                var envelope = new { Type = nameof(MapSnapshot), Payload = payload };
                var line = JsonConvert.SerializeObject(envelope,
                    new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.Auto });
                var bytes = Encoding.UTF8.GetBytes(line + Environment.NewLine);
                _ = Task.Run(() => SendAsync(destination, bytes));
            }
            catch (Exception ex) { Disconnect(ex); }
        }

        private async Task SendAsync(NamedPipeClientStream destination, byte[] bytes)
        {
            try
            {
                using (var timeout = new CancellationTokenSource(2000))
                    await destination.WriteAsync(bytes, 0, bytes.Length, timeout.Token).ConfigureAwait(false);
                lock (gate) busy = false;
            }
            catch (Exception ex) { Disconnect(ex); }
        }

        private void Disconnect(Exception ex)
        {
            NamedPipeClientStream old;
            bool report;
            lock (gate)
            {
                old = client;
                client = null;
                busy = joined = false;
                nextAttempt = Stopwatch.GetTimestamp() + 2 * Stopwatch.Frequency;
                report = !disposed && !warned;
                warned = true;
            }
            old?.Dispose();
            if (report) logger.LogWarning($"Companion snapshot pipe unavailable: {ex.Message}");
        }

        public void Dispose()
        {
            NamedPipeClientStream old;
            lock (gate)
            {
                disposed = true;
                old = client;
                client = null;
            }
            old?.Dispose();
        }
    }
}
