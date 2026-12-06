using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Analytics;

public sealed class IlluriaDistributionBuildTests
{
    [Test]
    public void WindowsBetaVersionAndAnalyticsOptOutMatchDistributionContract()
    {
        Assert.That(PlayerSettings.bundleVersion, Is.EqualTo("0.9.0-beta.1"));
        Assert.That(AnalyticsSettings.enabled, Is.False);
        Assert.That(AnalyticsSettings.initializeOnStartup, Is.False);
        var builder = AppDomain.CurrentDomain.GetAssemblies()
            .Select(assembly => assembly.GetType("BuildScripts.DiagnosticBuilder"))
            .Single(type => type != null);
        var guard = builder.GetMethod("AssertDistributionSettings", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.That(guard, Is.Not.Null);
        Assert.DoesNotThrow(() => guard.Invoke(null, null));
    }

    [Test]
    public void WindowsBetaContainsOnlySplashSetupAndIlluriaScenes()
    {
        var builder = AppDomain.CurrentDomain.GetAssemblies()
            .Select(assembly => assembly.GetType("BuildScripts.DiagnosticBuilder"))
            .Single(type => type != null);
        var method = builder.GetMethod("DistributionScenes", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.That(method, Is.Not.Null);
        var scenes = (string[])method.Invoke(null, null);
        Assert.That(scenes, Is.EqualTo(new[]
        {
            "Assets/Scenes/SplashScreen.unity", "Assets/Scenes/GameSetup.unity", "Assets/Scenes/Illuria.unity"
        }));
        foreach (var scene in scenes) Assert.That(System.IO.File.Exists(scene), Is.True, scene);
    }
}
