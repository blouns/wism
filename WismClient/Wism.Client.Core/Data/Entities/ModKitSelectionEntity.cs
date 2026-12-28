using System.Runtime.Serialization;

namespace Wism.Client.Data.Entities
{
    [DataContract]
    public sealed class ModKitSelectionEntity
    {
        [DataMember] public int SchemaVersion { get; set; } = 1;

        [DataMember] public string WismVersion { get; set; }

        [DataMember] public string ProfileId { get; set; }

        [DataMember] public string ProfileVersion { get; set; }

        [DataMember] public string[] PackIds { get; set; }

        [DataMember] public string[] PackVersions { get; set; }

        [DataMember] public string World { get; set; }

        [DataMember] public string ContentFingerprint { get; set; }

        /// <summary>
        /// Id from the mod root's <c>modroot.json</c>, or null for a root without one (the bundled base content).
        /// A save made against one root never loads against a different root, even if the fingerprint matches.
        /// </summary>
        [DataMember(EmitDefaultValue = false)] public string ModRootId { get; set; }
    }
}
