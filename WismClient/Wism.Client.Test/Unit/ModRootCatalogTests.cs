using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Wism.Client.Modules.Profiles;

namespace Wism.Client.Test.Unit;

[TestFixture]
public sealed class ModRootCatalogTests
{
    private string root = null!;

    [SetUp]
    public void SetUp()
    {
        this.root = Path.Combine(TestContext.CurrentContext.WorkDirectory, "mod-root-catalog-" + Guid.NewGuid().ToString("N"));
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(this.root))
        {
            Directory.Delete(this.root, true);
        }
    }

    [Test]
    public void Discover_ListsOnlyValidNamedRoots()
    {
        var user = Path.Combine(this.root, "user");
        this.Manifest(user, "b-folder", "{\"schemaVersion\":1,\"id\":\"warlords-classic\",\"displayName\":\"Warlords\"}");
        this.Manifest(user, "a-folder", "{\"schemaVersion\":1,\"id\":\"other\"}");
        this.Manifest(user, "bad-id", "{\"schemaVersion\":1,\"id\":\"../x\"}");
        this.Manifest(user, "bad-json", "{nope");
        this.Manifest(user, "future", "{\"schemaVersion\":2,\"id\":\"future\"}");
        Directory.CreateDirectory(Path.Combine(user, "no-manifest"));

        var entries = ModRootCatalog.Discover(new[] { user, Path.Combine(this.root, "missing") });

        Assert.That(entries.Select(e => e.Id), Is.EqualTo(new[] { "other", "warlords-classic" }));
        Assert.That(entries[1].DisplayName, Is.EqualTo("Warlords"));
        Assert.That(entries[1].Path, Is.EqualTo(Path.Combine(user, "b-folder")));
    }

    [Test]
    public void FindById_FirstSearchFolderWinsOnDuplicateIds()
    {
        var first = Path.Combine(this.root, "first");
        var second = Path.Combine(this.root, "second");
        this.Manifest(second, "copy", "{\"schemaVersion\":1,\"id\":\"warlords-classic\"}");
        this.Manifest(first, "original", "{\"schemaVersion\":1,\"id\":\"warlords-classic\"}");

        var entry = ModRootCatalog.FindById("WARLORDS-classic", new[] { first, second });

        Assert.That(entry!.Path, Is.EqualTo(Path.Combine(first, "original")));
        Assert.That(ModRootCatalog.FindById("absent", new[] { first, second }), Is.Null);
        Assert.That(ModRootCatalog.FindById(null, new[] { first }), Is.Null);
    }

    private void Manifest(string folder, string name, string json)
    {
        var dir = Path.Combine(folder, name);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, ModRootManifest.FileName), json);
    }
}
