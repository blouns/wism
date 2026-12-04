using System;

namespace Wism.Client.Persistence
{
    public sealed class AuthorizedSaveStore
    {
        private readonly RecoverySavePolicy policy;
        private readonly AtomicSaveStore store;

        public AuthorizedSaveStore(RecoverySavePolicy policy, AtomicSaveStore store = null)
        {
            this.policy = policy ?? throw new ArgumentNullException(nameof(policy));
            this.store = store ?? new AtomicSaveStore();
        }

        public void Save(RecoverySavePolicy.SavePermit permit, string path, Func<string> serialize)
        {
            policy.Require(permit);
            if (serialize == null) throw new ArgumentNullException(nameof(serialize));
            var json = serialize();
            policy.Require(permit);
            store.Write(path, json);
        }
    }
}
