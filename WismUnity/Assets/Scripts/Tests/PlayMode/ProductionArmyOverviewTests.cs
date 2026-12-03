using System.Collections;
using System.Linq;
using Assets.Scripts.Managers;
using Assets.Scripts.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using Wism.Client.Modules;

// Double-click army overview in both production panels. These tests locate the overview
// by object names only, so they compile before the overview exists and fail on behavior.
public sealed partial class ArmyUiInputTests
{
    private const string OverviewName = "ProductionArmyOverview";

    [UnityTest] public IEnumerator ArmyOverview_SingleCityDoubleClickShowsLiveValues() => CheckArmyOverview(false, 1280, 720);
    [UnityTest] public IEnumerator ArmyOverview_OwnedCitiesDoubleClickShowsLiveValues() => CheckArmyOverview(true, 1280, 720);
    [UnityTest] public IEnumerator ArmyOverview_FitsNarrowWindow() => CheckArmyOverview(false, 1024, 768);
    [UnityTest] public IEnumerator ArmyOverview_FitsUltrawideWindow() => CheckArmyOverview(true, 3440, 1440);

    private IEnumerator CheckArmyOverview(bool management, int width, int height)
    {
        int originalWidth = Screen.width, originalHeight = Screen.height;
        try
        {
            ApplyViewport(width, height);
            yield return WaitFor(() => Screen.width == width && Screen.height == height);
            var player = Game.Current.GetCurrentPlayer();
            City secondCity = management ? ClaimSecondProductionCity(player) : null;
            yield return null;
            var goldBefore = player.Gold;
            yield return OpenProductionWithDevice(management);
            var picker = GameObject.FindGameObjectWithTag("CityProductionPanel").GetComponent<CityProduction>();
            var city = player.Capitol;
            var kinds = city.Barracks.GetProductionKinds();
            var buttons = ArmyButtons(picker);
            var clicks = CountClicks(buttons);

            for (int index = 0; index < Mathf.Min(kinds.Count, buttons.Length); index++)
            {
                yield return DoubleClick(OptionCenter(buttons[index]));
                var overview = FindOverview();
                Assert.That(overview, Is.Not.Null, $"Double-clicking option {index + 1} opens the army overview.");
                AssertOverviewShows(overview, city, kinds[index]);
                AssertOverviewInsideScreen(overview);
                Assert.That(clicks[index], Is.InRange(1, 2), "The pair's clicks keep single-click selection semantics.");
                Assert.That(SelectedOption(picker), Is.EqualTo(index));
                Assert.That(picker.gameObject.activeSelf, Is.True);
                Assert.That(input.InputMode, Is.EqualTo(InputMode.UI));
                if (index == 0)
                {
                    // Evidence is captured while the modal is visible, after its content passed.
                    CaptureUiCanvasRestoring(picker.GetComponentInParent<Canvas>().rootCanvas,
                        $"army-overview-{(management ? "owned" : "single")}-{width}x{height}", width, height);
                    yield return null;
                    Assert.That(FindOverview(), Is.Not.Null, "Capturing must not dismiss the overview.");
                }

                // Dismiss alternately with OK, Escape and Enter.
                switch (index % 3)
                {
                    case 0:
                        yield return Click(OptionCenter(overview.transform.Find("OverviewPane/ArmyOverviewOkButton").GetComponent<Button>()));
                        break;
                    case 1:
                        yield return PressJourneyKey(Key.Escape);
                        break;
                    default:
                        yield return PressJourneyKey(Key.Enter);
                        break;
                }
                yield return null;
                Assert.That(FindOverview(), Is.Null, "The overview dismisses back to the panel.");
                Assert.That(picker.gameObject.activeSelf, Is.True, "Dismissing keeps the production panel open.");
                Assert.That(SelectedOption(picker), Is.EqualTo(index), "Dismissing keeps the selected option.");
                yield return new WaitForSecondsRealtime(0.5f);
            }

            Assert.That(city.Barracks.ProducingArmy(), Is.False, "The overview never starts production.");
            Assert.That(player.Gold, Is.EqualTo(goldBefore), "The overview never spends gold.");

            if (management)
            {
                yield return PressProductionControl(picker, "NextProductionCityButton");
                Assert.That(picker.GetViewModel().SelectedCity.City, Is.SameAs(secondCity));
                var secondKinds = secondCity.Barracks.GetProductionKinds();
                yield return DoubleClick(OptionCenter(buttons[0]));
                var overview = FindOverview();
                Assert.That(overview, Is.Not.Null);
                AssertOverviewShows(overview, secondCity, secondKinds[0]);
                yield return PressJourneyKey(Key.Escape);
                yield return null;
                Assert.That(FindOverview(), Is.Null);
                Assert.That(picker.GetViewModel().SelectedCity.City, Is.SameAs(secondCity), "Dismissing stays on the same city.");
                Assert.That(secondCity.Barracks.ProducingArmy(), Is.False);
            }
        }
        finally { ApplyViewport(originalWidth, originalHeight); }
    }

    // Two separate single clicks never open the overview, and the overview is modal:
    // clicks and number keys cannot reach the panel underneath.
    [UnityTest]
    public IEnumerator ArmyOverview_SingleClicksStaySingleAndModalBlocksClickThrough()
    {
        yield return OpenProductionWithDevice(false);
        var picker = GameObject.FindGameObjectWithTag("CityProductionPanel").GetComponent<CityProduction>();
        var buttons = ArmyButtons(picker);
        var kinds = Game.Current.GetCurrentPlayer().Capitol.Barracks.GetProductionKinds();
        Assert.That(kinds.Count, Is.GreaterThanOrEqualTo(2), "Fixture: the TestWorld capital must produce at least two kinds.");
        var clicks = CountClicks(buttons);

        yield return Click(OptionCenter(buttons[0]));
        yield return new WaitForSecondsRealtime(0.6f);
        yield return Click(OptionCenter(buttons[0]));
        yield return null;
        Assert.That(FindOverview(), Is.Null, "Slow clicks are two single clicks.");
        Assert.That(clicks[0], Is.EqualTo(2));
        yield return new WaitForSecondsRealtime(0.6f);

        yield return Click(OptionCenter(buttons[0]));
        yield return Click(OptionCenter(buttons[1]));
        yield return null;
        Assert.That(FindOverview(), Is.Null, "Quick clicks on different options are not a double-click.");
        Assert.That(SelectedOption(picker), Is.EqualTo(1));
        yield return new WaitForSecondsRealtime(0.6f);

        yield return DoubleClick(OptionCenter(buttons[0]));
        Assert.That(FindOverview(), Is.Not.Null);
        var before = clicks.Sum();
        var selected = SelectedOption(picker);
        yield return Click(OptionCenter(buttons[1]));
        yield return PressJourneyKey(Key.Digit2);
        Assert.That(clicks.Sum(), Is.EqualTo(before), "The open overview swallows clicks and number keys.");
        Assert.That(SelectedOption(picker), Is.EqualTo(selected));
        Assert.That(FindOverview(), Is.Not.Null, "A click on the shield does not dismiss the overview.");

        // The OK click that dismisses cannot also land on the panel.
        var ok = FindOverview().transform.Find("OverviewPane/ArmyOverviewOkButton").GetComponent<Button>();
        yield return Click(OptionCenter(ok));
        yield return null;
        Assert.That(FindOverview(), Is.Null);
        Assert.That(clicks.Sum(), Is.EqualTo(before));
        Assert.That(Game.Current.GetCurrentPlayer().Capitol.Barracks.ProducingArmy(), Is.False);
    }

    // Long or modded type names fit; missing portrait art falls back explicitly.
    [UnityTest]
    public IEnumerator ArmyOverview_LongNameFitsAndMissingPortraitFallsBack()
    {
        var city = Game.Current.GetCurrentPlayer().Capitol;
        var info = ModFactory.FindArmyInfo(city.Barracks.GetProductionKinds()[0].ArmyInfoName);
        var originalName = info.DisplayName;
        try
        {
            info.DisplayName = "Exceptionally Long Modded Mountain Heavy Infantry Regiment";
            yield return OpenProductionWithDevice(false);
            var picker = GameObject.FindGameObjectWithTag("CityProductionPanel").GetComponent<CityProduction>();
            yield return DoubleClick(OptionCenter(ArmyButtons(picker)[0]));
            var overview = FindOverview();
            Assert.That(overview, Is.Not.Null);
            var title = overview.transform.Find("OverviewPane/ArmyTypeText").GetComponent<Text>();
            Assert.That(title.text, Is.EqualTo(info.DisplayName));
            Canvas.ForceUpdateCanvases();
            AssertTextFits(title);

            var portrait = overview.transform.Find("OverviewPane/ArmyPortrait").GetComponent<Image>();
            var note = overview.transform.Find("OverviewPane/ArmyPortraitNote").GetComponent<Text>();
            var hasPortraitArt = Resources.Load<Sprite>("UI/ArmyPortraits/" + info.ShortName) != null;
            Assert.That(portrait.enabled && portrait.sprite != null, Is.True, "Missing portraits still show a picture.");
            if (hasPortraitArt)
                Assert.That(note.text, Is.Empty);
            else
                Assert.That(note.text, Does.Contain("map sprite"), "A fallback is labelled as one.");
        }
        finally { info.DisplayName = originalName; }
    }

    private City ClaimSecondProductionCity(Player owner)
    {
        var second = World.Current.GetCities()
            .Where(candidate => candidate.Player != owner &&
                candidate.Barracks.GetProductionKinds().Count > 0 &&
                candidate.GetTiles().All(tile => !tile.HasArmies()))
            .OrderBy(candidate => candidate.Barracks.GetProductionKinds().Count)
            .FirstOrDefault();
        Assert.That(second, Is.Not.Null, "TestWorld needs an unoccupied city with production to claim.");
        owner.ClaimCity(second);
        return second;
    }

    private static GameObject FindOverview() => GameObject.Find(OverviewName);

    private static void AssertOverviewShows(GameObject overview, City city, Wism.Client.Modules.Infos.ProductionInfo production)
    {
        var info = ModFactory.FindArmyInfo(production.ArmyInfoName);
        string Read(string name) => overview.transform.Find("OverviewPane/" + name).GetComponent<Text>().text;
        Assert.That(Read("ArmyTypeText"), Is.EqualTo(info.DisplayName));
        Assert.That(Read("ProducingCityText"), Does.Contain(city.DisplayName));
        Assert.That(Read("ArmyMovesText"), Does.EndWith(production.Moves.ToString()), "Move comes from this city's production definition.");
        Assert.That(Read("ArmyStrengthText"), Does.EndWith(production.Strength.ToString()), "Strength comes from this city's production definition.");
        var portrait = overview.transform.Find("OverviewPane/ArmyPortrait").GetComponent<Image>();
        Assert.That(portrait.enabled && portrait.sprite != null, Is.True);
    }

    private static void AssertOverviewInsideScreen(GameObject overview)
    {
        Canvas.ForceUpdateCanvases();
        var pane = (RectTransform)overview.transform.Find("OverviewPane");
        var canvas = pane.GetComponentInParent<Canvas>().rootCanvas;
        var camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
        var paneBounds = ScreenBounds(pane, camera);
        Assert.That(paneBounds.xMin, Is.GreaterThanOrEqualTo(-1f));
        Assert.That(paneBounds.yMin, Is.GreaterThanOrEqualTo(-1f));
        Assert.That(paneBounds.xMax, Is.LessThanOrEqualTo(Screen.width + 1f));
        Assert.That(paneBounds.yMax, Is.LessThanOrEqualTo(Screen.height + 1f));
        foreach (Transform child in pane)
        {
            var bounds = ScreenBounds((RectTransform)child, camera);
            Assert.That(paneBounds.Contains(bounds.min) && paneBounds.Contains(bounds.max - Vector2.one * 0.5f), Is.True,
                child.name + " stays inside the overview.");
            if (child.GetComponent<Text>() is Text text) AssertTextFits(text);
        }
    }

    private static void AssertTextFits(Text text)
    {
        var fitted = new TextGenerator();
        fitted.Populate(text.text, text.GetGenerationSettings(text.rectTransform.rect.size));
        var unbounded = new TextGenerator();
        unbounded.Populate(text.text, text.GetGenerationSettings(new Vector2(100000f, 100000f)));
        Assert.That(fitted.characterCountVisible, Is.EqualTo(unbounded.characterCountVisible), text.name + " must not truncate.");
    }

    private static int[] CountClicks(Button[] buttons)
    {
        var clicks = new int[buttons.Length];
        for (int i = 0; i < buttons.Length; i++)
        {
            int captured = i;
            buttons[i].onClick.AddListener(() => clicks[captured]++);
        }
        return clicks;
    }

    private static Vector2 OptionCenter(Button button)
    {
        var hit = button.GetComponent<WismHitArea>();
        return hit != null ? (Vector2)hit.GetVisualScreenBounds().center : ButtonCenter(button.transform);
    }

    private IEnumerator DoubleClick(Vector2 position)
    {
        yield return Click(position);
        yield return Click(position);
        yield return null;
    }

    // A-B-A within the double-click window is not a double-click on A; a real A-A is.
    [UnityTest] public IEnumerator ArmyOverview_ABAIsNotDoubleClickSingleCity() => CheckAbaThenAa(false);
    [UnityTest] public IEnumerator ArmyOverview_ABAIsNotDoubleClickOwnedCities() => CheckAbaThenAa(true);

    private IEnumerator CheckAbaThenAa(bool management)
    {
        if (management) ClaimSecondProductionCity(Game.Current.GetCurrentPlayer());
        yield return OpenProductionWithDevice(management);
        var picker = GameObject.FindGameObjectWithTag("CityProductionPanel").GetComponent<CityProduction>();
        var buttons = ArmyButtons(picker);
        Assert.That(Game.Current.GetCurrentPlayer().Capitol.Barracks.GetProductionKinds().Count, Is.GreaterThanOrEqualTo(2),
            "Fixture: the TestWorld capital must produce at least two kinds.");
        var a = OptionCenter(buttons[0]);
        var b = OptionCenter(buttons[1]);
        var clicks = CountClicks(buttons);

        // All three clicks must land inside one double-click window (0.35 s), otherwise an
        // implementation with independent per-option timers could pass on slow frames.
        // A slow run fails here as a timing failure; it is not retried.
        var firstClick = Time.realtimeSinceStartup;
        yield return Click(a);
        yield return Click(b);
        yield return Click(a);
        var thirdClick = Time.realtimeSinceStartup;
        Assert.That(thirdClick - firstClick, Is.LessThanOrEqualTo(0.35f),
            $"Precondition: A-B-A took {thirdClick - firstClick:F3}s, outside the 0.35s double-click window.");
        yield return null;
        Assert.That(FindOverview(), Is.Null, "A-B-A is three single clicks, not a double-click on A.");
        Assert.That(clicks[0], Is.EqualTo(2));
        Assert.That(clicks[1], Is.EqualTo(1));
        Assert.That(SelectedOption(picker), Is.EqualTo(0));
        yield return new WaitForSecondsRealtime(0.6f);

        yield return DoubleClick(a);
        var overview = FindOverview();
        Assert.That(overview, Is.Not.Null, "A real A-A double-click opens the overview.");
        Assert.That(overview.transform.Find("OverviewPane/ArmyTypeText").GetComponent<Text>().text,
            Is.EqualTo(ModFactory.FindArmyInfo(picker.GetViewModel().SelectedCity.City.Barracks.GetProductionKinds()[0].ArmyInfoName).DisplayName));
        yield return PressJourneyKey(Key.Escape);
        yield return null;
        Assert.That(FindOverview(), Is.Null);
    }

    // Keyboard focus stays inside the overview: arrows, Tab and submit never reach the panel.
    // Keys pressed on the frame the overview opens never dismiss it.
    [UnityTest] public IEnumerator ArmyOverview_KeyboardFocusTrappedSingleCity() => CheckOverviewFocusTrap(false);
    [UnityTest] public IEnumerator ArmyOverview_KeyboardFocusTrappedOwnedCities() => CheckOverviewFocusTrap(true);

    private IEnumerator CheckOverviewFocusTrap(bool management)
    {
        if (management) ClaimSecondProductionCity(Game.Current.GetCurrentPlayer());
        yield return OpenProductionWithDevice(management);
        var picker = GameObject.FindGameObjectWithTag("CityProductionPanel").GetComponent<CityProduction>();
        var buttons = ArmyButtons(picker);
        var city = picker.GetViewModel().SelectedCity.City;
        var a = OptionCenter(buttons[0]);
        var clicks = CountClicks(buttons);
        var producing = city.Barracks.ProducingArmy();
        var gold = Game.Current.GetCurrentPlayer().Gold;

        // Opening-frame control: the second click's release and Enter arrive in the same frame.
        yield return Click(a);
        InputSystem.QueueStateEvent(mouse, new MouseState { position = a }.WithButton(MouseButton.Left));
        yield return null;
        InputSystem.QueueStateEvent(mouse, new MouseState { position = a });
        InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.Enter));
        yield return null;
        InputSystem.QueueStateEvent(keyboard, new KeyboardState());
        yield return null;
        var overview = FindOverview();
        Assert.That(overview, Is.Not.Null, "Enter pressed on the opening frame must not dismiss the overview.");
        var ok = overview.transform.Find("OverviewPane/ArmyOverviewOkButton").gameObject;
        var before = clicks.Sum();
        var selected = SelectedOption(picker);

        foreach (var key in new[] { Key.UpArrow, Key.DownArrow, Key.LeftArrow, Key.RightArrow, Key.Tab })
        {
            yield return PressJourneyKey(key);
            Assert.That(FindOverview(), Is.Not.Null, key + " must not close the overview.");
            Assert.That(UnityEngine.EventSystems.EventSystem.current.currentSelectedGameObject, Is.SameAs(ok),
                key + " must not move focus out of the overview.");
        }

        // A click on the shield cannot steal focus for a later submit.
        yield return Click(new Vector2(4f, 4f));
        yield return null;
        Assert.That(UnityEngine.EventSystems.EventSystem.current.currentSelectedGameObject, Is.SameAs(ok));
        Assert.That(clicks.Sum(), Is.EqualTo(before), "No underlying option ran while the overview was open.");
        Assert.That(SelectedOption(picker), Is.EqualTo(selected));

        yield return PressJourneyKey(Key.Enter);
        yield return null;
        Assert.That(FindOverview(), Is.Null, "Submit on OK dismisses the overview.");
        Assert.That(clicks.Sum(), Is.EqualTo(before), "The dismissing submit cannot reach an underlying option.");
        Assert.That(picker.gameObject.activeSelf, Is.True);
        Assert.That(city.Barracks.ProducingArmy(), Is.EqualTo(producing));
        Assert.That(Game.Current.GetCurrentPlayer().Gold, Is.EqualTo(gold));
    }
}
