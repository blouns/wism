using System;

namespace Wism.Client.Persistence
{
    // The execution owner attests integrity; successful serialization never does.
    // Calls belong to the same synchronous execution thread as gameplay.
    public sealed class RecoverySavePolicy
    {
        private ExecutionEpoch epoch;
        private SavePermit permit;
        private bool rebuilding;

        public bool IsFaulted { get; private set; }

        public ExecutionEpoch BeginContextRebuild()
        {
            permit = null;
            rebuilding = true;
            epoch = new ExecutionEpoch(Guid.NewGuid(), 0);
            return epoch;
        }

        public void CompleteContextRebuild(ExecutionEpoch completed)
        {
            RequireEpoch(completed);
            if (!rebuilding) throw new InvalidOperationException("No execution context rebuild is pending.");
            rebuilding = false;
            IsFaulted = false;
        }

        // Only the owner of the current epoch may advance it. A stale owner (an older revision or a
        // replaced context) is refused without touching the current permit or epoch.
        public ExecutionEpoch BeginTransition(ExecutionEpoch expected)
        {
            RequireEpoch(expected);
            if (rebuilding || IsFaulted)
                throw new InvalidOperationException("Rebuild the execution context before executing gameplay.");
            permit = null;
            epoch = new ExecutionEpoch(epoch.SessionId, checked(epoch.Revision + 1));
            return epoch;
        }

        public void Fault()
        {
            IsFaulted = true;
            rebuilding = false;
            permit = null;
        }

        public SavePermit AttestCommittedHumanIdle(ExecutionEpoch completed, string humanId)
        {
            RequireEpoch(completed);
            if (rebuilding || IsFaulted)
                throw new InvalidOperationException("The execution context is not safe to save.");
            if (string.IsNullOrWhiteSpace(humanId)) throw new ArgumentException("A human identity is required.", nameof(humanId));
            permit = new SavePermit(completed, humanId);
            return permit;
        }

        public SavePermit GetCurrentPermit()
        {
            Require(permit);
            return permit;
        }

        public void Require(SavePermit candidate)
        {
            if (candidate == null || !ReferenceEquals(candidate, permit) ||
                !ReferenceEquals(candidate.Epoch, epoch) || rebuilding || IsFaulted)
                throw new InvalidOperationException("Safe Save refused: no current committed human-turn authorization.");
        }

        private void RequireEpoch(ExecutionEpoch candidate)
        {
            if (candidate == null || !ReferenceEquals(candidate, epoch))
                throw new InvalidOperationException("The execution epoch is stale or belongs to another context.");
        }

        public sealed class ExecutionEpoch
        {
            internal ExecutionEpoch(Guid sessionId, long revision)
            {
                SessionId = sessionId;
                Revision = revision;
            }

            public Guid SessionId { get; }
            public long Revision { get; }
        }

        public sealed class SavePermit
        {
            internal SavePermit(ExecutionEpoch epoch, string humanId)
            {
                Epoch = epoch;
                HumanId = humanId;
            }

            public ExecutionEpoch Epoch { get; }
            public string HumanId { get; }
        }
    }
}
