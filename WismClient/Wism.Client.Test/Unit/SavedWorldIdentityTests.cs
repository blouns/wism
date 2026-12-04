using System;
using System.IO;
using NUnit.Framework;
using Wism.Client.Data;

namespace Wism.Client.Test.Unit;

[TestFixture]
public sealed class SavedWorldIdentityTests
{
    [TestCase("Illuria", "TestWorld")]
    [TestCase("Illuria", "illuria")]
    [TestCase("Illuria ", "Illuria")]
    public void ConflictingPopulatedNamesRefused(string envelope, string core)
    {
        var error = Assert.Throws<SaveCompatibilityException>(() => SavedWorldIdentity.Resolve(envelope, core));
        Assert.That(error.Message, Does.Contain("two different worlds"));
    }

    [TestCase("Illuria", "Illuria", "Illuria")]
    [TestCase(null, "Illuria", "Illuria")]
    [TestCase("  ", "Illuria", "Illuria")]
    [TestCase("TestWorld", null, "TestWorld")]
    [TestCase("TestWorld", "", "TestWorld")]
    public void MatchingOrSingleLegacyNameResolves(string envelope, string core, string expected)
    {
        Assert.That(SavedWorldIdentity.Resolve(envelope, core), Is.EqualTo(expected));
    }

    [TestCase(null, null)]
    [TestCase("", " ")]
    public void MissingWorldNameRefusedWithoutDefaultGuess(string envelope, string core)
    {
        Assert.Throws<InvalidDataException>(() => SavedWorldIdentity.Resolve(envelope, core));
    }

    [Test]
    public void ResaveUsesLiveCoreNameOverConflictingPresentationName()
    {
        Assert.That(SavedWorldIdentity.ForResave("TestWorld", "Illuria"), Is.EqualTo("TestWorld"));
        Assert.That(SavedWorldIdentity.ForResave(null, "TestWorld"), Is.EqualTo("TestWorld"));
        Assert.Throws<InvalidOperationException>(() => SavedWorldIdentity.ForResave(" ", null));
    }
}
