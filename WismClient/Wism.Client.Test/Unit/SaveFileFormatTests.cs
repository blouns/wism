using NUnit.Framework;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Wism.Client.Data;

namespace Wism.Client.Test.Unit;

[TestFixture]
public sealed class SaveFileFormatTests
{
    private static JObject Current() => new JObject
    {
        ["SaveFormat"] = JObject.FromObject(SaveFileFormat.CreateMetadata("beta-test")),
        ["WismGameEntity"] = new JObject { ["CurrentPlayerIndex"] = 3 },
        ["ShowAiCombat"] = false
    };

    [Test]
    public void ProtectedCampaignRoundTripsWithoutTrustingPickerLabel()
    {
        var original = Current();
        var file = JObject.Parse(SaveEnvelope.Seal(original.ToString(), "My save"));
        file["DisplayName"] = "Other label";
        Assert.That(JToken.DeepEquals(original, SaveFileFormat.Read(file.ToString())), Is.True);
        Assert.Throws<SaveCompatibilityException>(() => SaveEnvelope.Open(file.ToString(), "Terminal"));
    }

    [TestCase("payload")]
    [TestCase("mac")]
    [TestCase("kind")]
    [TestCase("version")]
    [TestCase("missing")]
    public void RejectsDamagedEnvelope(string field)
    {
        var file = JObject.Parse(SaveEnvelope.Seal(Current().ToString(), "save"));
        if (field == "payload") file["Payload"] = "A" + (string)file["Payload"];
        if (field == "mac") file["Integrity"]["Mac"] = "wrong";
        if (field == "kind") file["SaveFormat"]["Kind"] = "Terminal";
        if (field == "version") file["SaveFormat"]["MinimumReaderVersion"] = 1;
        if (field == "missing") file.Remove("Integrity");
        Assert.Throws<SaveCompatibilityException>(() => SaveFileFormat.Read(file.ToString()));
    }

    [Test]
    public void LegacyNormalizationPreservesPayloadAndSource()
    {
        const string source = "{\"WismGameEntity\":{\"CurrentPlayerIndex\":3,\"Random\":{\"Seed\":17}},\"CustomOptional\":42}";
        var original = JObject.Parse(source);
        var migrated = SaveFileFormat.Read(source);
        Assert.That(JToken.DeepEquals(original["WismGameEntity"], migrated["WismGameEntity"]), Is.True);
        Assert.That((bool)migrated["ShowAiCombat"], Is.True);
        Assert.That((bool)migrated["ObserveAiMovement"], Is.True);
        Assert.That((int)migrated["CustomOptional"], Is.EqualTo(42));
        Assert.That(original["SaveFormat"], Is.Null);
        Assert.That(JToken.DeepEquals(migrated, SaveFileFormat.Read(migrated.ToString())), Is.True);
    }

    [Test]
    public void CurrentVersionRoundTripsWithoutChangingOptionalData()
    {
        var root = Current();
        root["OptionalFutureLabel"] = "kept";
        Assert.That(JToken.DeepEquals(root, SaveFileFormat.Read(root.ToString())), Is.True);
    }

    [TestCase("SchemaVersion", "0")]
    [TestCase("SchemaVersion", "-1")]
    [TestCase("SchemaVersion", "1.5")]
    [TestCase("SchemaVersion", "\"1\"")]
    [TestCase("SchemaVersion", "null")]
    [TestCase("SchemaVersion", "9999999999999999999")]
    [TestCase("MinimumReaderVersion", "0")]
    [TestCase("MinimumReaderVersion", "null")]
    public void InvalidVersionsAreRejected(string property, string value)
    {
        var root = Current();
        root["SaveFormat"][property] = JToken.Parse(value);
        Assert.Throws<SaveCompatibilityException>(() => SaveFileFormat.Read(root.ToString()));
    }

    [TestCase(4, 1)]
    [TestCase(4, 4)]
    [TestCase(1, 2)]
    public void FutureOrInconsistentVersionsAreRejected(int schema, int minimum)
    {
        var root = Current();
        root["SaveFormat"]["SchemaVersion"] = schema;
        root["SaveFormat"]["MinimumReaderVersion"] = minimum;
        Assert.Throws<SaveCompatibilityException>(() => SaveFileFormat.Read(root.ToString()));
    }

    [Test]
    public void SchemaOneRemainsReadableWithoutRewritingItsHeader()
    {
        var root = Current();
        root["SaveFormat"]["SchemaVersion"] = 1;
        root["SaveFormat"]["MinimumReaderVersion"] = 1;
        Assert.That(JToken.DeepEquals(root, SaveFileFormat.Read(root.ToString())), Is.True);
    }

    [Test]
    public void NewSemanticStateRequiresTheVersionThreeReader()
    {
        var header = SaveFileFormat.CreateMetadata("beta-test");
        Assert.That(header.SchemaVersion, Is.EqualTo(3));
        Assert.That(header.MinimumReaderVersion, Is.EqualTo(3));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void HeroOrderCannotBeReadAsAnOlderSave(bool legacy)
    {
        var root = Current();
        root["WismGameEntity"]["HeroRecruitment"] = new JObject
        {
            ["Order"] = new JArray(1, 0), ["NextIndex"] = 0
        };
        if (legacy) root.Remove("SaveFormat");
        else root["SaveFormat"]["MinimumReaderVersion"] = 2;
        Assert.Throws<SaveCompatibilityException>(() => SaveFileFormat.Read(root.ToString()));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void PendingControlChangesCannotMasqueradeAsOlderSchema(bool legacy)
    {
        var root = Current();
        if (legacy) root.Remove("SaveFormat");
        else
        {
            root["SaveFormat"]["SchemaVersion"] = 1;
            root["SaveFormat"]["MinimumReaderVersion"] = 1;
        }
        root["PendingPlayerControls"] = new JArray(new JObject { ["ClanName"] = "Sirians" });
        Assert.Throws<SaveCompatibilityException>(() => SaveFileFormat.Read(root.ToString()));
    }

    [Test]
    public void PendingControlsRequireMinimumReaderTwoAndCanonicalFieldName()
    {
        var root = Current();
        root["SaveFormat"]["MinimumReaderVersion"] = 1;
        root["PendingPlayerControls"] = new JArray(new JObject { ["ClanName"] = "Sirians" });
        Assert.Throws<SaveCompatibilityException>(() => SaveFileFormat.Read(root.ToString()));
        root["SaveFormat"]["MinimumReaderVersion"] = 2;
        root["pendingPlayerControls"] = root["PendingPlayerControls"].DeepClone();
        root.Remove("PendingPlayerControls");
        Assert.Throws<SaveCompatibilityException>(() => SaveFileFormat.Read(root.ToString()));
    }

    [TestCase("null")]
    [TestCase("[]")]
    [TestCase("{}")]
    public void InvalidHeaderIsNotTreatedAsLegacy(string header)
    {
        var root = Current();
        root["SaveFormat"] = JToken.Parse(header);
        Assert.Throws<SaveCompatibilityException>(() => SaveFileFormat.Read(root.ToString()));
    }

    [Test]
    public void MissingCampaignIsRejected()
    {
        Assert.Throws<SaveCompatibilityException>(() => SaveFileFormat.Read("{}"));
        var root = Current();
        root.Remove("WismGameEntity");
        Assert.Throws<SaveCompatibilityException>(() => SaveFileFormat.Read(root.ToString()));
    }

    [Test]
    public void IncorrectHeaderCasingCannotBypassValidation()
    {
        Assert.Throws<SaveCompatibilityException>(() => SaveFileFormat.Read(
            "{\"saveFormat\":{\"SchemaVersion\":2},\"WismGameEntity\":{}}"));
    }

    [Test]
    public void DuplicateVersionCannotBypassValidation()
    {
        Assert.Throws<JsonReaderException>(() => SaveFileFormat.Read(
            "{\"SaveFormat\":null,\"SaveFormat\":{},\"WismGameEntity\":{}}"));
    }
}
