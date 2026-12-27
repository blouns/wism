using Assets.Scripts.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;

public class WindowsDisplaySettingsTests
{
    private static readonly Vector2Int Desktop = new Vector2Int(1920, 1080);
    private static readonly Vector2Int Small = new Vector2Int(1280, 720);

    [TestCase("")]
    [TestCase("W:2560x1440")]
    [TestCase("W:1600x900")]
    [TestCase("X:1280x720")]
    [TestCase("F:0x0")]
    public void MissingOrUnsupportedPairUsesDesktopFullscreen(string preference)
    {
        var settings = new WindowsDisplaySettings(Desktop,
            new[] { Small, new Vector2Int(2560, 1440), Vector2Int.zero }, preference);
        Assert.That(settings.Preference, Is.EqualTo("F:1920x1080"));
    }

    [Test]
    public void EmptyListStillSupportsDesktop()
    {
        var choice = new WindowsDisplaySettings(Desktop, new Vector2Int[0], "W:1920x1080");
        Assert.That(choice.CanCycle, Is.False);
        Assert.That(choice.Windowed, Is.True);
        Assert.That(choice.Size, Is.EqualTo(Desktop));
    }

    [TestCase("-screen-fullscreen", true)]
    [TestCase("-SCREEN-WIDTH", true)]
    [TestCase("-screen-height", true)]
    [TestCase("-window-mode", true)]
    [TestCase("-popupwindow", true)]
    [TestCase("-logFile", false)]
    public void LaunchOverrides(string flag, bool expected)
    {
        Assert.That(WindowsDisplaySettings.HasDisplayOverride(new[] { "game.exe", flag, "0" }), Is.EqualTo(expected));
    }

    [Test]
    public void OnlyApplyPersistsAndReopeningDiscardsDraft()
    {
        var root = new GameObject("Menu");
        Button Row(string name)
        {
            var row = new GameObject(name, typeof(RectTransform), typeof(Button));
            row.transform.SetParent(root.transform);
            new GameObject("Label", typeof(RectTransform), typeof(Text)).transform.SetParent(row.transform);
            return row.GetComponent<Button>();
        }

        try
        {
            var mode = Row("Mode");
            var size = Row("Resolution");
            var apply = Row("Apply");
            string saved = "";
            WindowsDisplaySettings Open() => new WindowsDisplaySettings(Desktop, new[] { Small, Desktop, Small }, saved);
            var refresh = WindowsDisplaySettings.Connect(mode, size, apply, Open, value =>
            {
                saved = value;
                return Open();
            });
            refresh();
            mode.onClick.Invoke();
            size.onClick.Invoke();
            Assert.That(saved, Is.Empty);
            refresh();
            Assert.That(mode.GetComponentInChildren<Text>().text, Is.EqualTo("Mode: Fullscreen"));
            Assert.That(size.GetComponentInChildren<Text>().text, Does.Contain("1920 x 1080"));

            mode.onClick.Invoke();
            size.onClick.Invoke();
            apply.onClick.Invoke();
            Assert.That(saved, Is.EqualTo("W:1280x720"));
            Assert.That(Open().Windowed, Is.True);
            Assert.That(Open().Size, Is.EqualTo(Small));
            size.onClick.Invoke();
            Assert.That(size.GetComponentInChildren<Text>().text, Does.Contain("1920 x 1080"));
            Assert.That(saved, Is.EqualTo("W:1280x720"));
            mode.onClick.Invoke();
            size.onClick.Invoke();
            apply.onClick.Invoke();
            Assert.That(Open().Preference, Is.EqualTo("F:1280x720"));
        }
        finally
        {
            Object.DestroyImmediate(root);
        }
    }
}
