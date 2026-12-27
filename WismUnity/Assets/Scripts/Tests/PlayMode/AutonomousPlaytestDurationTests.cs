using System;
using Assets.Scripts.Telemetry;
using NUnit.Framework;

public sealed class AutonomousPlaytestDurationTests
{
    [Test]
    public void ClassicImportNeedsExplicitSelectionAndSource()
    {
        Assert.That(AutonomousPlaytest.SelectClassic(Array.Empty<string>(), out _), Is.False);
        var installed = new[] { "-wismModRoot", "warlords-classic" };
        Assert.That(AutonomousPlaytest.SelectClassic(installed, out var source), Is.True);
        Assert.That(source, Is.Null);
        var import = new[] { "-wismModRoot", "warlords-classic", "-wism-classic-source", "Stock Game" };
        Assert.That(AutonomousPlaytest.SelectClassic(import, out source), Is.True);
        Assert.That(source, Is.EqualTo("Stock Game"));
    }

    [TestCase("-wism-classic-source Game")]
    [TestCase("-wismModRoot unknown")]
    [TestCase("-wismModRoot warlords-classic -wism-classic-source")]
    [TestCase("-wismModRoot warlords-classic -wism-classic-source -batchmode")]
    [TestCase("-wismModRoot warlords-classic -wismModRoot warlords-classic")]
    public void InvalidClassicOptionsCannotFallBackToBundledContent(string commandLine)
    {
        Assert.Throws<ArgumentException>(() => AutonomousPlaytest.SelectClassic(commandLine.Split(' '), out _));
    }

    [Test]
    public void AbsentDurationRetainsTwoHourDefault()
    {
        Assert.That(AutonomousPlaytest.ParseDurationSeconds(Array.Empty<string>()), Is.EqualTo(7200));
        Assert.That(AutonomousPlaytest.ParseDurationSeconds(new[] { "WISM.exe", "-wism-autoplay", "-batchmode" }),
            Is.EqualTo(7200));
    }

    [TestCase("60", 60)]
    [TestCase("900", 900)]
    [TestCase("7200", 7200)]
    public void AcceptsBoundedIntegerSeconds(string value, int expected)
    {
        Assert.That(AutonomousPlaytest.ParseDurationSeconds(
            new[] { "WISM.exe", "-wism-autoplay", "-wism-autoplay-seconds", value, "-batchmode" }), Is.EqualTo(expected));
    }

    [TestCase("59")]
    [TestCase("7201")]
    [TestCase("0")]
    [TestCase("-1")]
    [TestCase("2147483648")]
    [TestCase("1.5")]
    [TestCase("1e3")]
    [TestCase("")]
    [TestCase(" 900")]
    [TestCase("+900")]
    [TestCase("-batchmode")]
    [TestCase(null)]
    public void RejectsInvalidValueInsteadOfFallingBackToTwoHours(string value)
    {
        Assert.Throws<ArgumentException>(() => AutonomousPlaytest.ParseDurationSeconds(
            new[] { "-wism-autoplay", "-wism-autoplay-seconds", value }));
    }

    [Test]
    public void RejectsMissingValue()
    {
        Assert.Throws<ArgumentException>(() => AutonomousPlaytest.ParseDurationSeconds(
            new[] { "-wism-autoplay", "-wism-autoplay-seconds" }));
    }

    [Test]
    public void RejectsDuplicateOptionEvenWhenValuesAgree()
    {
        Assert.Throws<ArgumentException>(() => AutonomousPlaytest.ParseDurationSeconds(
            new[] { "-wism-autoplay-seconds", "900", "-wism-autoplay-seconds", "900" }));
    }

    [Test]
    public void RejectsMissingArguments()
    {
        Assert.Throws<ArgumentNullException>(() => AutonomousPlaytest.ParseDurationSeconds(null));
    }
}
