using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Assets.Scripts.CommandProcessors;
using Assets.Scripts.Managers;
using Assets.Scripts.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.TestTools;
using UnityEngine.UI;
using Wism.Client.Commands.Players;
using Wism.Client.Core;
using Wism.Client.Core.Armies;
using Wism.Client.MapObjects;
using Wism.Client.Modules;

// Regression coverage for the delivery dock layout, consecutive delivery prompts, and
// production option number keys.
public sealed partial class ArmyUiInputTests
{
    private const string LongArmyName = "Marton 1st Heavy Infantry of the Far Northern Watch";

    // Delivery dock: message fits, is centered in the band above the buttons, and never
    // overlaps OK / End Report, for long names across narrow and wide viewports.
    [UnityTest] public IEnumerator DeliveryDock_MessageCenteredAboveButtons1024() => CheckDeliveryMessageLayout(1024, 768);
    [UnityTest] public IEnumerator DeliveryDock_MessageCenteredAboveButtons1920() => CheckDeliveryMessageLayout(1920, 1080);
    [UnityTest] public IEnumerator DeliveryDock_MessageCenteredAboveButtons3440() => CheckDeliveryMessageLayout(3440, 1440);

    private IEnumerator CheckDeliveryMessageLayout(int width, int height)
    {
        int originalWidth = Screen.width, originalHeight = Screen.height;
        var session = BeginDeliveries(2);
        try
        {
            ApplyViewport(width, height);
            yield return WaitFor(() => Screen.width == width && Screen.height == height);
            yield return PumpDeliveries(session, 2);
            var panel = session.Panel;
            Assert.That(panel.IsActive(), Is.True, "The delivery processor must show the first arrival.");
            Canvas.ForceUpdateCanvases();

            var root = (RectTransform)panel.transform;
            var message = root.Find("Message").GetComponent<Text>();
            Assert.That(message.text, Is.EqualTo(ArrivalText(session, 0)));
            Assert.That(message.alignment, Is.EqualTo(TextAnchor.MiddleCenter));

            var canvas = panel.GetComponentInParent<Canvas>();
            var camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            var panelBounds = ScreenBounds(root, camera);
            var messageBounds = ScreenBounds(message.rectTransform, camera);
            var ok = ScreenBounds((RectTransform)root.Find("OkButton"), camera);
            var end = ScreenBounds((RectTransform)EndReportButton(root), camera);
            var buttonsTop = Mathf.Max(ok.yMax, end.yMax);

            Assert.That(messageBounds.yMin, Is.GreaterThanOrEqualTo(buttonsTop - 1f), "Message cannot overlap OK / End Report.");
            Assert.That(messageBounds.yMax, Is.LessThan(panelBounds.yMax - 1f), "Message needs top padding inside the dock.");
            Assert.That(messageBounds.xMin, Is.GreaterThan(panelBounds.xMin));
            Assert.That(messageBounds.xMax, Is.LessThan(panelBounds.xMax));
            var bandCenter = (buttonsTop + panelBounds.yMax) * 0.5f;
            Assert.That(messageBounds.center.y, Is.EqualTo(bandCenter).Within(panelBounds.height * 0.05f),
                "A message-only dock centers its text between the buttons and the dock top.");

            var fitted = new TextGenerator();
            fitted.Populate(message.text, message.GetGenerationSettings(message.rectTransform.rect.size));
            var unbounded = new TextGenerator();
            unbounded.Populate(message.text, message.GetGenerationSettings(new Vector2(100000f, 100000f)));
            Assert.That(fitted.characterCountVisible, Is.EqualTo(unbounded.characterCountVisible),
                "Long army and city names must fit without truncation.");

            CaptureUiCanvasRestoring(canvas, $"delivery-dock-{width}x{height}", width, height);
        }
        finally
        {
            EndDeliveries(session);
            ApplyViewport(originalWidth, originalHeight);
        }
    }

    // Consecutive arrivals, mouse: OK on arrival 1 leaves arrival 2 neutral and waiting.
    [UnityTest]
    public IEnumerator DeliveryDock_ConsecutiveArrivalStartsNeutralAfterMouseOk()
    {
        var session = BeginDeliveries(3);
        try
        {
            yield return PumpDeliveries(session, 2);
            var root = session.Panel.transform;
            yield return Click(ButtonCenter(root.Find("OkButton")));
            // Move away so hover feedback cannot be mistaken for a latched press.
            InputSystem.QueueStateEvent(mouse, new MouseState { position = new Vector2(Screen.width * 0.5f, Screen.height - 4f) });
            yield return PumpDeliveries(session, 3);

            Assert.That(session.Review.ArmiesDeliveredResult.Count, Is.EqualTo(2), "One click acknowledges exactly one arrival.");
            Assert.That(session.Panel.IsActive(), Is.True);
            Assert.That(root.Find("Message").GetComponent<Text>().text, Is.EqualTo(ArrivalText(session, 1)));
            Assert.That(session.Panel.Answer, Is.Null);
            Assert.That(session.Panel.Cancelled, Is.False);
            AssertNeutralButtons(root);

            for (int frame = 0; frame < 10; frame++)
            {
                session.Processor.Execute(session.Command);
                yield return null;
            }
            Assert.That(session.Review.ArmiesDeliveredResult.Count, Is.EqualTo(2), "Arrival 2 needs its own input.");
            AssertNeutralButtons(root);
        }
        finally { EndDeliveries(session); }
    }

    // Consecutive arrivals, keyboard: Enter acknowledges one arrival per press.
    [UnityTest]
    public IEnumerator DeliveryDock_KeyboardSubmitAcknowledgesOneArrivalPerPress()
    {
        var session = BeginDeliveries(3);
        try
        {
            yield return PumpDeliveries(session, 2);
            InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.Enter));
            yield return PumpDeliveries(session, 1);
            // Hold Enter: a held key is not a new press.
            yield return PumpDeliveries(session, 3);
            InputSystem.QueueStateEvent(keyboard, new KeyboardState());
            yield return PumpDeliveries(session, 3);

            var root = session.Panel.transform;
            Assert.That(session.Review.ArmiesDeliveredResult.Count, Is.EqualTo(2));
            Assert.That(root.Find("Message").GetComponent<Text>().text, Is.EqualTo(ArrivalText(session, 1)));
            AssertNeutralButtons(root);

            yield return PressJourneyKey(Key.NumpadEnter);
            yield return PumpDeliveries(session, 2);
            Assert.That(session.Review.ArmiesDeliveredResult.Count, Is.EqualTo(1));
            Assert.That(root.Find("Message").GetComponent<Text>().text, Is.EqualTo(ArrivalText(session, 2)));
        }
        finally { EndDeliveries(session); }
    }

    // A pointer press that began on arrival 1 and is released after arrival 2 opens must
    // not acknowledge arrival 2 (no click-through or phantom dismissal).
    [UnityTest]
    public IEnumerator DeliveryDock_PressHeldAcrossTransitionDoesNotAcknowledgeNextArrival()
    {
        var session = BeginDeliveries(2);
        try
        {
            yield return PumpDeliveries(session, 2);
            var root = session.Panel.transform;
            var okPoint = ButtonCenter(root.Find("OkButton"));
            InputSystem.QueueStateEvent(mouse, new MouseState { position = okPoint }.WithButton(MouseButton.Left));
            yield return PumpDeliveries(session, 1);
            // Enter acknowledges arrival 1 while the mouse is still down over OK.
            InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.Enter));
            yield return PumpDeliveries(session, 1);
            InputSystem.QueueStateEvent(keyboard, new KeyboardState());
            yield return PumpDeliveries(session, 2);
            Assert.That(session.Review.ArmiesDeliveredResult.Count, Is.EqualTo(1));
            Assert.That(session.Panel.IsActive(), Is.True);

            InputSystem.QueueStateEvent(mouse, new MouseState { position = okPoint });
            yield return PumpDeliveries(session, 3);
            Assert.That(session.Review.ArmiesDeliveredResult.Count, Is.EqualTo(1),
                "Releasing the earlier press cannot acknowledge the next arrival.");
            Assert.That(session.Panel.IsActive(), Is.True);
            Assert.That(session.Panel.Answer, Is.Null);

            yield return Click(okPoint);
            yield return PumpDeliveries(session, 2);
            Assert.That(session.Review.ArmiesDeliveredResult.Count, Is.Zero, "A fresh click acknowledges it.");
        }
        finally { EndDeliveries(session); }
    }

    [UnityTest]
    public IEnumerator DeliveryDock_RazedDestinationShowsSourceAndAcceptsEndReport()
    {
        var session = BeginDeliveries(2);
        try
        {
            var arrival = session.Arrivals[0];
            arrival.DestinationCity = null;
            yield return PumpDeliveries(session, 2);
            var root = session.Panel.transform;
            Assert.That(session.Panel.IsActive(), Is.True);
            Assert.That(root.Find("Message").GetComponent<Text>().text,
                Is.EqualTo($"{arrival.DisplayName} reaches {arrival.ProductionCity.DisplayName}"));
            yield return Click(ButtonCenter(EndReportButton(root)));
            yield return PumpDeliveries(session, 2);
            Assert.That(session.Review.ArmiesDeliveredResult.Count, Is.Zero);
        }
        finally { EndDeliveries(session); }
    }

    // End Report still dismisses the whole remaining batch, and a later delivery reopens fresh.
    [UnityTest]
    public IEnumerator DeliveryDock_EndReportDismissesBatchAndLaterDeliveryReopensFresh()
    {
        var session = BeginDeliveries(3);
        try
        {
            yield return PumpDeliveries(session, 2);
            yield return Click(ButtonCenter(session.Panel.transform.Find("OkButton")));
            yield return PumpDeliveries(session, 2);
            Assert.That(session.Review.ArmiesDeliveredResult.Count, Is.EqualTo(2));
            yield return Click(ButtonCenter(EndReportButton(session.Panel.transform)));
            yield return PumpDeliveries(session, 2);
            Assert.That(session.Review.ArmiesDeliveredResult.Count, Is.Zero, "End Report clears the remaining arrivals.");
        }
        finally { EndDeliveries(session); }

        var later = BeginDeliveries(1);
        try
        {
            // A stationary pointer may legitimately highlight the reopened End Report button.
            InputSystem.QueueStateEvent(mouse, new MouseState { position = new Vector2(Screen.width * 0.5f, Screen.height - 4f) });
            yield return PumpDeliveries(later, 3);
            Assert.That(later.Review.ArmiesDeliveredResult.Count, Is.EqualTo(1), "The new arrival still needs its own input.");
            Assert.That(later.Panel.IsActive(), Is.True);
            Assert.That(later.Panel.Answer, Is.Null);
            Assert.That(later.Panel.Cancelled, Is.False);
            AssertNeutralButtons(later.Panel.transform);
        }
        finally { EndDeliveries(later); }
    }

    [UnityTest]
    public IEnumerator DeliveryDock_FreshEndReportImmediatelyAfterOpeningRelease()
    {
        var session = BeginDeliveries(3);
        try
        {
            InputSystem.QueueStateEvent(mouse, new MouseState().WithButton(MouseButton.Left));
            yield return null;
            yield return PumpDeliveries(session, 1);
            var point = ButtonCenter(EndReportButton(session.Panel.transform));
            Assert.That(session.Panel.AwaitingPointerRelease, Is.True);
            InputSystem.QueueStateEvent(mouse, new MouseState { position = point });
            yield return null;
            Assert.That(session.Review.ArmiesDeliveredResult.Count, Is.EqualTo(3));
            // No idle frame between the old release and the next press.
            InputSystem.QueueStateEvent(mouse, new MouseState { position = point }.WithButton(MouseButton.Left));
            yield return null;
            InputSystem.QueueStateEvent(mouse, new MouseState { position = point });
            yield return null;
            yield return PumpDeliveries(session, 1);
            Assert.That(session.Review.ArmiesDeliveredResult.Count, Is.Zero);
            Assert.That(session.Panel.IsActive(), Is.False);
            Assert.That(session.Command.ArmiesToRenew, Is.Empty);
        }
        finally { EndDeliveries(session); }
    }

    // Keyboard focus on End Report: Enter submits End Report (whole batch), never default OK.
    [UnityTest]
    public IEnumerator DeliveryDock_EnterOnSelectedEndReportDismissesBatch()
    {
        var session = BeginDeliveries(3);
        try
        {
            yield return PumpDeliveries(session, 2);
            var end = EndReportButton(session.Panel.transform);
            EventSystem.current.SetSelectedGameObject(end.gameObject);
            yield return null;
            yield return PressJourneyKey(Key.Enter);
            Assert.That(session.Panel.Cancelled, Is.True, "Enter submits the selected End Report.");
            Assert.That(session.Panel.Answer, Is.Null, "Enter must not also apply the default OK.");
            yield return PumpDeliveries(session, 3);
            Assert.That(session.Review.ArmiesDeliveredResult.Count, Is.Zero,
                "Enter on a selected End Report ends the report instead of acknowledging one arrival.");
        }
        finally
        {
            EventSystem.current.SetSelectedGameObject(null);
            EndDeliveries(session);
        }
    }

    // Production number keys: single-city panel and owned-cities report.
    [UnityTest] public IEnumerator ProductionHotkeys_SingleCityNumbersMatchButtons() => CheckProductionHotkeys(false);
    [UnityTest] public IEnumerator ProductionHotkeys_OwnedCitiesNumbersMatchButtons() => CheckProductionHotkeys(true);

    private IEnumerator CheckProductionHotkeys(bool management)
    {
        City secondCity = null;
        if (management)
        {
            // Two-city fixture: the owned-cities report needs a city to switch to.
            var owner = Game.Current.GetCurrentPlayer();
            secondCity = World.Current.GetCities()
                .Where(candidate => candidate.Player != owner &&
                    candidate.Barracks.GetProductionKinds().Count > 0 &&
                    candidate.GetTiles().All(tile => !tile.HasArmies()))
                .OrderBy(candidate => candidate.Barracks.GetProductionKinds().Count)
                .FirstOrDefault();
            Assert.That(secondCity, Is.Not.Null, "TestWorld needs an unoccupied city with production to claim.");
            owner.ClaimCity(secondCity);
            Assert.That(owner.GetCities().Count, Is.GreaterThanOrEqualTo(2));
            yield return null;
        }
        yield return OpenProductionWithDevice(management);
        var picker = GameObject.FindGameObjectWithTag("CityProductionPanel").GetComponent<CityProduction>();
        var city = Game.Current.GetCurrentPlayer().Capitol;
        var optionCount = city.Barracks.GetProductionKinds().Count;
        Assert.That(optionCount, Is.GreaterThan(0));
        var buttons = ArmyButtons(picker);
        var prod = picker.GetComponentsInChildren<Button>().Single(button => button.name == "ProdButton");
        var clicks = new int[buttons.Length];
        for (int i = 0; i < buttons.Length; i++)
        {
            int captured = i;
            buttons[i].onClick.AddListener(() => clicks[captured]++);
        }

        for (int number = 1; number <= Mathf.Min(optionCount, buttons.Length); number++)
        {
            // Top row and numpad, pressed alone and together: one action per press.
            foreach (var keys in new[]
                     {
                         new[] { Key.Digit1 + (number - 1) },
                         new[] { Key.Numpad1 + (number - 1) },
                         new[] { Key.Digit1 + (number - 1), Key.Numpad1 + (number - 1) },
                     })
            {
                var before = clicks[number - 1];
                InputSystem.QueueStateEvent(keyboard, new KeyboardState(keys));
                yield return null;
                yield return null;
                InputSystem.QueueStateEvent(keyboard, new KeyboardState());
                yield return null;
                Assert.That(clicks[number - 1] - before, Is.EqualTo(1), $"Key {number} ({string.Join("+", keys)}) acts once.");
                Assert.That(SelectedOption(picker), Is.EqualTo(number - 1), "The key selects the same option as its button.");
                Assert.That(prod.IsInteractable(), Is.True, "Selection by key enables Prod exactly like a click.");
            }
        }
        Assert.That(city.Barracks.ProducingArmy(), Is.False, "A number key selects; it never starts production on its own.");

        // Unassigned numbers do nothing.
        var selected = SelectedOption(picker);
        var total = clicks.Sum();
        for (int number = optionCount + 1; number <= 9; number++)
        {
            yield return PressJourneyKey(Key.Digit1 + (number - 1));
            yield return PressJourneyKey(Key.Numpad1 + (number - 1));
        }
        Assert.That(clicks.Sum(), Is.EqualTo(total));
        Assert.That(SelectedOption(picker), Is.EqualTo(selected));

        // Disabled options stay blocked: non-interactable, and a disabled Button component.
        buttons[0].interactable = false;
        try
        {
            yield return PressJourneyKey(Key.Digit1);
            Assert.That(clicks.Sum(), Is.EqualTo(total), "A non-interactable option ignores its number.");
        }
        finally { buttons[0].interactable = true; }
        buttons[0].enabled = false;
        try
        {
            yield return PressJourneyKey(Key.Digit1);
            Assert.That(clicks.Sum(), Is.EqualTo(total), "A disabled Button component ignores its number.");
        }
        finally { buttons[0].enabled = true; }
        yield return null;

        // A real modal prompt that owns input blocks the keys even when it does not cover
        // the option's center.
        var prompt = UnityUtilities.GameObjectHardFind("YesNoBox").GetComponent<YesNoBox>();
        var promptRect = (RectTransform)prompt.transform;
        var promptAnchorMin = promptRect.anchorMin;
        var promptAnchorMax = promptRect.anchorMax;
        var promptPivot = promptRect.pivot;
        var promptPosition = promptRect.anchoredPosition;
        var promptSize = promptRect.sizeDelta;
        var interactive = unity.InteractiveUI;
        try
        {
            unity.InteractiveUI = true;
            prompt.Ask("Hotkey partial modal");
            promptRect.anchorMin = promptRect.anchorMax = promptRect.pivot = Vector2.one;
            promptRect.anchoredPosition = Vector2.zero;
            promptRect.sizeDelta = new Vector2(120f, 60f);
            yield return null;
            Canvas.ForceUpdateCanvases();
            var hits = new List<RaycastResult>();
            EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current) { position = ButtonCenter(buttons[0].transform) }, hits);
            Assert.That(hits.Count > 0 && (hits[0].gameObject.transform == buttons[0].transform ||
                hits[0].gameObject.transform.IsChildOf(buttons[0].transform)), Is.True,
                "Precondition: the partial modal leaves the option's center uncovered.");
            Assert.That(prompt.IsActive(), Is.True);
            yield return PressJourneyKey(Key.Digit1);
            Assert.That(clicks.Sum(), Is.EqualTo(total), "An open modal prompt owns number keys even off the option.");
        }
        finally
        {
            prompt.Clear();
            promptRect.anchorMin = promptAnchorMin;
            promptRect.anchorMax = promptAnchorMax;
            promptRect.pivot = promptPivot;
            promptRect.anchoredPosition = promptPosition;
            promptRect.sizeDelta = promptSize;
            unity.InteractiveUI = interactive;
        }
        yield return null;

        // A modal overlay over the panel blocks the keys.
        var canvas = picker.GetComponentInParent<Canvas>().rootCanvas;
        var shield = new GameObject("HotkeyTestModalShield", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster), typeof(Image));
        shield.transform.SetParent(canvas.transform, false);
        var shieldCanvas = shield.GetComponent<Canvas>();
        shieldCanvas.overrideSorting = true;
        shieldCanvas.sortingOrder = 32000;
        var shieldRect = (RectTransform)shield.transform;
        shieldRect.anchorMin = Vector2.zero;
        shieldRect.anchorMax = Vector2.one;
        shieldRect.offsetMin = shieldRect.offsetMax = Vector2.zero;
        shield.GetComponent<Image>().color = new Color(0, 0, 0, 0.25f);
        try
        {
            yield return null;
            yield return PressJourneyKey(Key.Digit1);
            Assert.That(clicks.Sum(), Is.EqualTo(total), "A modal over production must swallow number keys.");
        }
        finally { Object.Destroy(shield); }
        yield return null;

        // Focused text entry blocks the keys.
        var fieldObject = new GameObject("HotkeyTestTextEntry", typeof(RectTransform), typeof(Image), typeof(InputField));
        fieldObject.transform.SetParent(canvas.transform, false);
        var fieldRect = (RectTransform)fieldObject.transform;
        fieldRect.anchorMin = fieldRect.anchorMax = new Vector2(0.5f, 0.95f);
        fieldRect.sizeDelta = new Vector2(200, 30);
        var label = new GameObject("Text", typeof(RectTransform), typeof(Text)).GetComponent<Text>();
        label.transform.SetParent(fieldObject.transform, false);
        label.font = prod.GetComponentInChildren<Text>(true).font;
        var field = fieldObject.GetComponent<InputField>();
        field.textComponent = label;
        try
        {
            EventSystem.current.SetSelectedGameObject(fieldObject);
            field.ActivateInputField();
            yield return null;
            yield return null;
            yield return PressJourneyKey(Key.Digit1);
            Assert.That(clicks.Sum(), Is.EqualTo(total), "Typing a digit into a text field cannot pick production.");
        }
        finally
        {
            EventSystem.current.SetSelectedGameObject(null);
            Object.Destroy(fieldObject);
        }
        yield return null;

        // After the blockers are gone the same key works again.
        yield return PressJourneyKey(Key.Digit1);
        Assert.That(clicks[0], Is.GreaterThan(0));
        Assert.That(clicks.Sum(), Is.EqualTo(total + 1));

        if (management)
        {
            Assert.That(picker.GetViewModel().Cities.Count, Is.GreaterThanOrEqualTo(2));
            yield return PressProductionControl(picker, "NextProductionCityButton");
            var nextCity = picker.GetViewModel().SelectedCity.City;
            Assert.That(nextCity, Is.Not.SameAs(city));
            Assert.That(nextCity, Is.SameAs(secondCity));
            var nextCount = Mathf.Min(nextCity.Barracks.GetProductionKinds().Count, buttons.Length);
            Assert.That(nextCount, Is.GreaterThan(0));
            Assert.That(SelectedOption(picker), Is.EqualTo(-1), "Switching cities clears the selection.");
            yield return PressJourneyKey(Key.Digit1 + (nextCount - 1));
            Assert.That(SelectedOption(picker), Is.EqualTo(nextCount - 1), "Bindings follow the new city's options.");
            var current = SelectedOption(picker);
            var beforeUnassigned = clicks.Sum();
            yield return PressJourneyKey(Key.Digit1 + nextCount);
            Assert.That(SelectedOption(picker), Is.EqualTo(current), "Numbers past the new city's options are unassigned.");
            Assert.That(clicks.Sum(), Is.EqualTo(beforeUnassigned));
        }

        yield return PressProductionControl(picker, "ExitButton");
        yield return WaitFor(() => input.InputMode == InputMode.Game && !picker.gameObject.activeSelf);
        var afterClose = clicks.Sum();
        yield return PressJourneyKey(Key.Digit1);
        Assert.That(clicks.Sum(), Is.EqualTo(afterClose), "A closed panel ignores number keys.");
    }

    private sealed class DeliverySession
    {
        public Player Player;
        public int PriorTurn;
        public bool PriorInteractive;
        public bool PriorUnityEnabled;
        public RenewProductionProcessor Processor;
        public RenewProductionCommand Command;
        public ReviewProductionCommand Review;
        public List<ArmyInTraining> Arrivals;
        public YesNoBox Panel;
    }

    private DeliverySession BeginDeliveries(int count)
    {
        var player = Game.Current.GetCurrentPlayer();
        var city = player.Capitol;
        var info = ModFactory.FindArmyInfo(city.Barracks.GetProductionKinds()[0].ArmyInfoName);
        var session = new DeliverySession
        {
            Player = player,
            PriorTurn = player.Turn,
            PriorInteractive = unity.InteractiveUI,
            PriorUnityEnabled = unity.enabled,
            Arrivals = new List<ArmyInTraining>(),
            Panel = UnityUtilities.GameObjectHardFind("ReviewDeliveriesPanel").GetComponent<YesNoBox>(),
        };
        for (int i = 0; i < count; i++)
        {
            session.Arrivals.Add(new ArmyInTraining
            {
                ArmyInfo = info,
                DisplayName = i == 0 ? LongArmyName : $"Marton {i + 1}th Griffins",
                ProductionCity = city,
                DestinationCity = city,
            });
        }

        // The renew processor opens production instead of reports on turn 1.
        typeof(Player).GetProperty(nameof(Player.Turn)).SetValue(player, System.Math.Max(2, player.Turn));
        unity.enabled = false;
        unity.InteractiveUI = true;
        session.Review = new ReviewProductionCommand(manager.ControllerProvider.CityController, player);
        typeof(ReviewProductionCommand).GetProperty(nameof(ReviewProductionCommand.ArmiesDeliveredResult))
            .SetValue(session.Review, new List<ArmyInTraining>(session.Arrivals));
        typeof(ReviewProductionCommand).GetProperty(nameof(ReviewProductionCommand.ArmiesProducedResult))
            .SetValue(session.Review, new List<ArmyInTraining>());
        session.Command = new RenewProductionCommand(manager.ControllerProvider.CityController, player, session.Review);
        session.Processor = new RenewProductionProcessor(manager.LoggerFactory, unity);
        return session;
    }

    // Drives the real delivery processor once per frame, as the command loop does.
    private static IEnumerator PumpDeliveries(DeliverySession session, int frames)
    {
        for (int frame = 0; frame < frames; frame++)
        {
            if (session.Review.ArmiesDeliveredResult.Count > 0)
                session.Processor.Execute(session.Command);
            yield return null;
        }
    }

    private void EndDeliveries(DeliverySession session)
    {
        session.Panel.Clear();
        typeof(Player).GetProperty(nameof(Player.Turn)).SetValue(session.Player, session.PriorTurn);
        unity.InteractiveUI = session.PriorInteractive;
        unity.enabled = session.PriorUnityEnabled;
        input.SetInputMode(InputMode.Game);
    }

    private static string ArrivalText(DeliverySession session, int index)
        => $"{session.Arrivals[index].DisplayName} reaches {session.Arrivals[index].DestinationCity.DisplayName}";

    private static void AssertNeutralButtons(Transform root)
    {
        var selected = EventSystem.current.currentSelectedGameObject;
        Assert.That(selected == null || !selected.transform.IsChildOf(root), Is.True,
            "No delivery button may keep keyboard selection from the previous arrival.");
        var state = typeof(Selectable).GetProperty("currentSelectionState",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        foreach (var control in new[] { root.Find("OkButton"), EndReportButton(root) })
        {
            var button = control.GetComponent<Button>();
            Assert.That(state.GetValue(button).ToString(), Is.EqualTo("Normal"), control.name + " must start neutral.");
        }
    }

    // The authored prefab names End Report "CancelButton"; scene instances may rename it
    // "AcceptAllButton". Resolve both, like the existing dock tests.
    private static Transform EndReportButton(Transform root)
    {
        var end = root.Find("CancelButton") ?? root.Find("AcceptAllButton");
        Assert.That(end, Is.Not.Null, "Delivery dock needs an End Report button.");
        return end;
    }

    private static Vector2 ButtonCenter(Transform button)
    {
        var rect = (RectTransform)button;
        var canvas = rect.GetComponentInParent<Canvas>();
        var camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
        return RectTransformUtility.WorldToScreenPoint(camera, rect.TransformPoint(rect.rect.center));
    }

    private static Rect ScreenBounds(RectTransform rect, Camera camera)
    {
        var corners = new Vector3[4];
        rect.GetWorldCorners(corners);
        var min = RectTransformUtility.WorldToScreenPoint(camera, corners[0]);
        var max = RectTransformUtility.WorldToScreenPoint(camera, corners[2]);
        return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
    }

    private void CaptureUiCanvasRestoring(Canvas canvas, string name, int width, int height)
    {
        var originalMode = canvas.renderMode;
        var originalCamera = canvas.worldCamera;
        var originalPlane = canvas.planeDistance;
        try { CaptureUiCanvas(canvas, name, width, height); }
        finally
        {
            canvas.renderMode = originalMode;
            canvas.worldCamera = originalCamera;
            canvas.planeDistance = originalPlane;
        }
    }

    private static Button[] ArmyButtons(CityProduction picker)
        => (Button[])typeof(CityProduction).GetField("armyButtons",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(picker);

    private static int SelectedOption(CityProduction picker)
        => (int)typeof(CityProduction).GetField("armySelectedIndex",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(picker);
}
