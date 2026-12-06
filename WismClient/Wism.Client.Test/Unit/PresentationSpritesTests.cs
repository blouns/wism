using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Wism.Client.Modules.Profiles;

namespace Wism.Client.Test.Unit;

[TestFixture]
public sealed class PresentationSpritesTests
{
    private string pack = null!;

    [SetUp]
    public void SetUp()
    {
        this.pack = Path.Combine(TestContext.CurrentContext.WorkDirectory, "sprites-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(this.pack, "sprites"));
        File.WriteAllBytes(Path.Combine(this.pack, "sprites", "sheet.png"), PngHeader(64, 32));
        File.WriteAllText(Path.Combine(this.pack, "sprites", "fake.png"), "not a png at all, just text");
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(this.pack))
        {
            Directory.Delete(this.pack, true);
        }
    }

    [Test]
    public void ValidSprites_ProduceNoIssues_AndParseInKeyOrder()
    {
        var catalog = JObject.Parse("{\"sprites\":{" +
            "\"terrain/Grass\":{\"image\":\"sprites/sheet.png\",\"rect\":[0,0,32,32]}," +
            "\"army/Sirians/LightInfantry\":{\"image\":\"sprites/sheet.png\",\"rect\":[32,0,32,32],\"pivot\":[0.5,0],\"pixelsPerUnit\":16}}}");

        var report = new ModKitValidationReport();
        PresentationSprites.Validate(report, this.pack, catalog, "catalog.json");

        Assert.That(report.Issues, Is.Empty, string.Join("; ", report.Issues.Select(i => i.Code)));
        var sprites = PresentationSprites.Parse(catalog);
        Assert.That(sprites.Select(s => s.Key), Is.EqualTo(new[] { "army/Sirians/LightInfantry", "terrain/Grass" }));
        Assert.That(sprites[0].PivotY, Is.EqualTo(0f));
        Assert.That(sprites[0].PixelsPerUnit, Is.EqualTo(16f));
    }

    [TestCase("{\"weather/Rain\":{\"image\":\"sprites/sheet.png\"}}", "visual-sprite-key-invalid")]
    [TestCase("{\"terrain\":{\"image\":\"sprites/sheet.png\"}}", "visual-sprite-key-invalid")]
    [TestCase("{\"terrain/Grass\":{\"image\":\"../outside.png\"}}", "visual-sprite-image-invalid")]
    [TestCase("{\"terrain/Grass\":{\"image\":\"sprites/sheet.bmp\"}}", "visual-sprite-image-invalid")]
    [TestCase("{\"terrain/Grass\":{\"image\":\"sprites/missing.png\"}}", "visual-sprite-image-missing")]
    [TestCase("{\"terrain/Grass\":{\"image\":\"sprites/fake.png\"}}", "visual-sprite-image-missing")]
    [TestCase("{\"terrain/Grass\":{\"image\":\"sprites/sheet.png\",\"rect\":[40,0,32,32]}}", "visual-sprite-rect-invalid")]
    [TestCase("{\"terrain/Grass\":{\"image\":\"sprites/sheet.png\",\"rect\":[0,0,32]}}", "visual-sprite-rect-invalid")]
    [TestCase("{\"terrain/Grass\":{\"image\":\"sprites/sheet.png\",\"pixelsPerUnit\":0}}", "visual-sprite-ppu-invalid")]
    [TestCase("{\"terrain/Grass\":{\"image\":\"sprites/sheet.png\",\"pivot\":[2,0]}}", "visual-sprite-pivot-invalid")]
    public void BadSprites_AreRejectedWithASpecificCode(string sprites, string code)
    {
        var catalog = JObject.Parse("{\"sprites\":" + sprites + "}");

        var report = new ModKitValidationReport();
        PresentationSprites.Validate(report, this.pack, catalog, "catalog.json");

        Assert.That(report.Issues.Select(i => i.Code), Does.Contain(code));
    }

    [Test]
    public void CatalogWithoutSprites_IsStillValid()
    {
        var report = new ModKitValidationReport();
        PresentationSprites.Validate(report, this.pack, JObject.Parse("{\"terrain\":{\"Grass\":{\"palette\":\"x\"}}}"), "catalog.json");

        Assert.That(report.Issues, Is.Empty);
    }

    private static byte[] PngHeader(int width, int height)
    {
        var bytes = new byte[33];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' }.CopyTo(bytes, 0);
        bytes[16] = (byte)(width >> 24); bytes[17] = (byte)(width >> 16); bytes[18] = (byte)(width >> 8); bytes[19] = (byte)width;
        bytes[20] = (byte)(height >> 24); bytes[21] = (byte)(height >> 16); bytes[22] = (byte)(height >> 8); bytes[23] = (byte)height;
        return bytes;
    }
}
