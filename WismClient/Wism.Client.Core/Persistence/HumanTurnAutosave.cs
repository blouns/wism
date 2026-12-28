using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;

namespace Wism.Client.Persistence
{
    public sealed class HumanTurnAutosave
    {
        public const string Filename = "WISM-Autosave.json";
        private readonly RecoverySavePolicy policy;
        private readonly AtomicSaveStore store;
        private readonly string path;
        private readonly Dictionary<string, long> completedTurns = new Dictionary<string, long>(StringComparer.Ordinal);
        private Guid session;
        private bool publishing;

        public HumanTurnAutosave(string directory, RecoverySavePolicy policy, AtomicSaveStore store = null)
        {
            if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException("A save directory is required.", nameof(directory));
            this.policy = policy ?? throw new ArgumentNullException(nameof(policy));
            this.store = store ?? new AtomicSaveStore();
            path = Path.Combine(Path.GetFullPath(directory), Filename);
        }

        // Call synchronously after startup work completes, before the first order.
        // isLivingHuman is an execution-owner attestation, not a serialization test.
        public bool SaveAtHumanTurnStart(RecoverySavePolicy.SavePermit permit, long turn,
            bool isLivingHuman, Func<string> serialize)
        {
            policy.Require(permit);
            if (!isLivingHuman) return false;
            if (turn < 0) throw new ArgumentOutOfRangeException(nameof(turn));
            if (serialize == null) throw new ArgumentNullException(nameof(serialize));
            if (publishing) throw new InvalidOperationException("An autosave publication is already in progress.");
            SelectSession(permit);
            var previous = store.Exists(path) ? ReadCatalog() : null;
            if (previous != null && previous.SessionId == session)
                foreach (var item in previous.CompletedTurns)
                    if (!completedTurns.TryGetValue(item.Key, out var value) || item.Value > value)
                        completedTurns[item.Key] = item.Value;
            if (completedTurns.TryGetValue(permit.HumanId, out var completed) && turn <= completed) return false;

            publishing = true;
            try
            {
                var json = serialize();
                if (string.IsNullOrWhiteSpace(json)) throw new InvalidDataException("An autosave snapshot is required.");
                policy.Require(permit);
                var next = new Catalog
                {
                    Version = 1,
                    SessionId = session,
                    CompletedTurns = new Dictionary<string, long>(completedTurns, StringComparer.Ordinal),
                    Latest = new Generation
                    {
                        SessionId = permit.Epoch.SessionId,
                        HumanId = permit.HumanId,
                        Turn = turn,
                        SnapshotJson = json
                    },
                    Prior = previous?.Latest
                };
                next.CompletedTurns[permit.HumanId] = turn;
                // A single atomic container commits the pair together, so a failed
                // publication cannot rotate away either previously good generation.
                store.Write(path, JsonConvert.SerializeObject(next));
                completedTurns[permit.HumanId] = turn;
                return true;
            }
            finally { publishing = false; }
        }

        // Manual/mid-turn loads must not masquerade as a newly completed startup.
        // Call after reconstruction, without replaying startup rewards.
        public void SuppressRestoredTurn(RecoverySavePolicy.SavePermit permit, long turn)
        {
            policy.Require(permit);
            if (turn < 0) throw new ArgumentOutOfRangeException(nameof(turn));
            if (publishing) throw new InvalidOperationException("An autosave publication is already in progress.");
            SelectSession(permit);
            if (!completedTurns.TryGetValue(permit.HumanId, out var completed) || turn > completed)
                completedTurns[permit.HumanId] = turn;
        }

        public Generation ReadGeneration(bool previous)
        {
            // A damaged latest record must not strand an intact earlier turn.
            // Publication still requires a valid ledger and both records.
            var catalog = previous ? ReadVersionedCatalog() : ReadCatalog(requireValidPrior: false);
            var result = previous ? catalog.Prior : catalog.Latest;
            if (result == null) throw new FileNotFoundException("No preceding autosave generation is available.", path);
            if (!Valid(result)) throw new InvalidDataException("Invalid autosave checkpoint.");
            return result;
        }

        private void SelectSession(RecoverySavePolicy.SavePermit permit)
        {
            if (session == permit.Epoch.SessionId) return;
            completedTurns.Clear();
            session = permit.Epoch.SessionId;
        }

        private Catalog ReadVersionedCatalog()
        {
            var catalog = JsonConvert.DeserializeObject<Catalog>(store.Read(path));
            if (catalog == null || catalog.Version != 1)
                throw new InvalidDataException("The autosave catalog is invalid or unsupported.");
            return catalog;
        }

        private Catalog ReadCatalog(bool requireValidPrior = true)
        {
            var catalog = ReadVersionedCatalog();
            if (!Valid(catalog.Latest) ||
                catalog.SessionId != catalog.Latest.SessionId || catalog.CompletedTurns == null ||
                !catalog.CompletedTurns.TryGetValue(catalog.Latest.HumanId, out var turn) || turn != catalog.Latest.Turn ||
                (requireValidPrior && catalog.Prior != null && !Valid(catalog.Prior)))
                throw new InvalidDataException("The autosave catalog is invalid or unsupported.");
            foreach (var entry in catalog.CompletedTurns)
                if (string.IsNullOrWhiteSpace(entry.Key) || entry.Value < 0)
                    throw new InvalidDataException("The autosave boundary ledger is invalid.");
            return catalog;
        }

        private static bool Valid(Generation generation) =>
            generation != null && generation.SessionId != Guid.Empty && generation.Turn >= 0 &&
            !string.IsNullOrWhiteSpace(generation.HumanId) && !string.IsNullOrWhiteSpace(generation.SnapshotJson);

        public sealed class Generation
        {
            public Guid SessionId { get; set; }
            public string HumanId { get; set; }
            public long Turn { get; set; }
            public string SnapshotJson { get; set; }
        }

        private sealed class Catalog
        {
            public int Version { get; set; }
            public Guid SessionId { get; set; }
            public Dictionary<string, long> CompletedTurns { get; set; }
            public Generation Latest { get; set; }
            public Generation Prior { get; set; }
        }
    }
}
