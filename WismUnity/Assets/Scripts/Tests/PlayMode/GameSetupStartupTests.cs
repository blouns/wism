using System.Collections;
using System.Linq;
using Assets.Scripts.Managers;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Wism.Client.Core;

public sealed partial class GameSetupPointerMatrixTests
{
    [UnityTest]
    public IEnumerator Startup_OriginalArtworkAndAudio_RenderOnceThenInitializeSelectedGame()
    {
        var texture = Resources.Load<Texture2D>("UI/Startup/LetTheWarBegin");
        var clip = Resources.Load<AudioClip>("UI/Startup/LetTheBattleBegin");
        Assert.That(texture, Is.Not.Null, "The original START illustration must ship.");
        Assert.That(clip, Is.Not.Null, "The original START clip must ship.");
        Assert.That(clip.length, Is.InRange(3.4f, 3.6f));
        var setup = Object.FindAnyObjectByType<GameSetup>();
        var expected = Settings().Players.Select(Identity).ToArray();
        float volume = AudioListener.volume;
        bool paused = AudioListener.pause;
        try
        {
            setup.StartButton();
            var presentation = setup.GetComponent<GameStartPresentation>();
            Assert.That(presentation.IsPresenting, Is.True);
            Assert.That(Game.IsInitialized(), Is.False, "The interlude precedes, not replaces, initialization.");
            setup.StartButton();
            setup.LoadButton();
            setup.ModSettingsButton();
            Assert.That(SceneManager.GetActiveScene().name, Is.EqualTo("GameSetup"));
            var images = Object.FindObjectsByType<RawImage>(FindObjectsSortMode.None)
                .Where(image => image.name == "LetTheWarBegin").ToArray();
            Assert.That(images.Length, Is.EqualTo(1));
            Assert.That(images[0].texture, Is.SameAs(texture));
            var source = images[0].GetComponentInParent<AudioSource>();
            Assert.That(source.clip, Is.SameAs(clip));
            Assert.That(source.loop, Is.False);
            Assert.That(source.spatialBlend, Is.Zero);
            Assert.That(Find<Button>("StartButton").interactable, Is.False);
            Assert.That(Find<Button>("LoadButton").interactable, Is.False);
            Canvas.ForceUpdateCanvases();
            AssertOnScreen(images[0].rectTransform, new Vector2Int(Screen.width, Screen.height), 1f);
            yield return GameSetupModSettingsFlowTests.CaptureSetupCanvas(images[0].gameObject, "start-original-war-begin.png");
            if (UnityManager.RequiresSilentAudio(Application.isBatchMode, System.Environment.GetCommandLineArgs()))
                Assert.That(source.isPlaying, Is.False);
            Assert.That(AudioListener.volume, Is.EqualTo(volume));
            Assert.That(AudioListener.pause, Is.EqualTo(paused));
            Assert.That(Settings().Players.Select(Identity), Is.EqualTo(expected));
            yield return WaitFor(() => SceneManager.GetActiveScene().name == "Illuria" && Game.IsInitialized(), "START interlude to initialized game");
            Assert.That(Game.Current.Players.Select(player => player.Clan.ShortName),
                Is.EqualTo(expected.Select(identity => identity.Split(':')[0])));
            Assert.That(Object.FindAnyObjectByType<GameStartPresentation>(), Is.Null);
        }
        finally
        {
            AudioListener.volume = volume;
            AudioListener.pause = paused;
        }
    }

    [UnityTest]
    public IEnumerator Startup_CancelRestoresControlsWithoutStartingGame()
    {
        var setup = Object.FindAnyObjectByType<GameSetup>();
        var presentation = setup.gameObject.AddComponent<GameStartPresentation>();
        var controls = setup.GetComponentInParent<Canvas>().GetComponentsInChildren<Selectable>(true);
        var states = controls.Select(control => control.interactable).ToArray();
        int completions = 0;
        Assert.That(presentation.Begin(() => completions++), Is.True);
        Assert.That(presentation.Begin(() => completions++), Is.False, "Repeated requests cannot replay audio or completion.");
        presentation.enabled = false;
        yield return null;
        Assert.That(presentation.IsPresenting, Is.False);
        Assert.That(completions, Is.Zero);
        Assert.That(controls.Select(control => control.interactable), Is.EqualTo(states));
        Assert.That(GameObject.Find("LetTheWarBegin"), Is.Null);
        Assert.That(Game.IsInitialized(), Is.False);
    }

    [UnityTest]
    public IEnumerator Startup_RealtimeCompletionOncePreservesPausedAudio()
    {
        var setup = Object.FindAnyObjectByType<GameSetup>();
        var presentation = setup.gameObject.AddComponent<GameStartPresentation>();
        float scale = Time.timeScale;
        float volume = AudioListener.volume;
        bool paused = AudioListener.pause;
        int completions = 0;
        try
        {
            Time.timeScale = 0f;
            AudioListener.pause = true;
            AudioListener.volume = .25f;
            Assert.That(presentation.Begin(() => completions++), Is.True);
            float deadline = Time.realtimeSinceStartup + 10f;
            while (presentation.IsPresenting && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(presentation.IsPresenting, Is.False);
            yield return null;
            Assert.That(completions, Is.EqualTo(1));
            Assert.That(AudioListener.pause, Is.True);
            Assert.That(AudioListener.volume, Is.EqualTo(.25f));
            Assert.That(Game.IsInitialized(), Is.False, "Only the supplied completion owns scene loading.");
        }
        finally
        {
            presentation.enabled = false;
            Time.timeScale = scale;
            AudioListener.volume = volume;
            AudioListener.pause = paused;
        }
    }
}

public sealed class GameStartAudioPolicyTests
{
    [TestCase(false, "", false, 1f, true)]
    [TestCase(true, "", false, 1f, false)]
    [TestCase(false, "-wism-mute-audio", false, 1f, false)]
    [TestCase(false, "-noaudio", false, 1f, false)]
    [TestCase(false, "-runTests", false, 1f, false)]
    [TestCase(false, "-wism-autoplay", false, 1f, false)]
    [TestCase(false, "", true, 1f, false)]
    [TestCase(false, "", false, 0f, false)]
    public void StartupAudio_RespectsSilentModesAndListener(bool batch, string argument, bool paused, float volume, bool expected)
    {
        Assert.That(GameStartPresentation.MayPlayAudio(batch, new[] { argument }, paused, volume), Is.EqualTo(expected));
    }
}
