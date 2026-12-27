using System;
using System.Collections;
using System.IO;
using System.Linq;
using Assets.Scripts.Managers;
using Assets.Scripts.UI;
using Newtonsoft.Json;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.TestTools;
using UnityEngine.UI;

public sealed partial class ArmyUiInputTests
{
    [UnityTest]
    public IEnumerator SupportedSavePicker_BlankNamesStayEditableAndNeverConfirm()
    {
        var picker = unity.SaveLoadPicker;
        using (var saves = new SaveDirectoryScope("blank-save-name"))
        {
            var file = Path.Combine(saves.Directory, "WISM8.SAV");
            File.WriteAllText(file, JsonConvert.SerializeObject(new { DisplayName = " " }));
            var original = File.ReadAllBytes(file);
            try
            {
                picker.Initialize(unity, true);
                yield return null;
                picker.SetCurrentItem(7);
                var field = picker.transform.Find("Filename8").GetComponent<InputField>();
                var confirm = picker.GetComponentsInChildren<Button>().Single(b =>
                    b.GetComponentInChildren<Text>()?.text == "Save 8");
                Assert.That(confirm.interactable, Is.False, "Existing blank name");
                foreach (var blank in new[] { "", "   ", "\u00a0" })
                {
                    field.text = "Edited";
                    Assert.That(confirm.interactable, Is.True);
                    field.text = blank;
                    Assert.That(confirm.interactable, Is.False);
                    ExecuteEvents.Execute(confirm.gameObject, new BaseEventData(EventSystem.current), ExecuteEvents.submitHandler);
                    picker.Ok();
                    yield return null;
                    Assert.That(picker.IsInitialized(), Is.True);
                    Assert.That(picker.OkCancelResult, Is.EqualTo(OkCancel.Picking));
                    Assert.That(picker.SelectedIndex, Is.EqualTo(7));
                    Assert.That(File.ReadAllBytes(file), Is.EqualTo(original));
                }
                var hint = picker.transform.Find("SaveNameNeeded").GetComponent<Text>();
                Assert.That(hint.text, Is.EqualTo("Type a name for slot 8."));
                Assert.That(hint.raycastTarget, Is.False);
                Assert.That(hint.preferredWidth, Is.LessThanOrEqualTo(hint.rectTransform.rect.width));
                Assert.That(hint.preferredHeight, Is.LessThanOrEqualTo(hint.rectTransform.rect.height));
                picker.SetCurrentItem(1);
                Assert.That(hint.gameObject.activeSelf, Is.False);
                Assert.That(confirm.interactable, Is.True);
                field.text = " Corrected ";
                Assert.That(picker.SelectedIndex, Is.EqualTo(7));
                Assert.That(picker.GetCurrentSaveName(), Is.EqualTo(" Corrected "));
                Assert.That(confirm.interactable, Is.True);
                picker.Cancel();
                picker.Initialize(unity, false);
                yield return null;
                picker.SetCurrentItem(7);
                Assert.That(hint.gameObject.activeSelf, Is.False);
                Assert.That(confirm.interactable, Is.True, "Load must allow a legacy blank name.");
                picker.Ok();
                Assert.That(picker.OkCancelResult, Is.EqualTo(OkCancel.Ok));
                Assert.That(File.ReadAllBytes(file), Is.EqualTo(original));
            }
            finally { picker.Cancel(); }
        }
    }

    [UnityTest]
    public IEnumerator SupportedSavePicker_LongNameSlot8AndRepeatedOpenPreserveSelection()
    {
        // Test-owned evidence stays under the isolated root for runner accounting and retention.
        var directory = PlayModeSaveIsolation.CreateTestDirectory("supported-picker");
        var previousDirectory = PersistanceManager.SaveDirectory;
        const string longName = "Illuria Grey Dwarves navy practice - ready";
        try
        {
            PersistanceManager.SaveDirectory = directory;
            var path = Path.Combine(directory, "WISM8.SAV");
            File.WriteAllText(path, JsonConvert.SerializeObject(new { DisplayName = longName }));
            var original = File.ReadAllBytes(path);
            var picker = unity.SaveLoadPicker;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                picker.Initialize(unity, false);
                yield return null;
                AssertPickerTextBindings(picker.transform);
                Assert.That(picker.SelectedIndex, Is.EqualTo(-1));
                var field = picker.transform.Find("Filename8").GetComponent<InputField>();
                Assert.That(field.text, Is.EqualTo(longName));
                Assert.That(field.characterLimit, Is.Zero);
                AssertCompletePickerName(field, longName);
                yield return PressJourneyButton(picker.GetComponentsInChildren<Button>().Single(button => button.name == "Button8"));
                Assert.That(picker.SelectedIndex, Is.EqualTo(7));
                Assert.That(picker.GetCurrentFilename(), Is.EqualTo(path));
                Assert.That(picker.GetCurrentSaveName(), Is.EqualTo(longName));
                picker.Cancel();
                Assert.That(picker.SelectedIndex, Is.EqualTo(-1));
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(original));
            }
        }
        finally
        {
            unity.SaveLoadPicker.Cancel();
            PersistanceManager.SaveDirectory = previousDirectory;
        }
    }

    [UnityTest]
    public IEnumerator SupportedSavePicker_SaveReopenPreservesOldNameAndRefitsEdits()
    {
        // Test-owned evidence stays under the isolated root for runner accounting and retention.
        var directory = PlayModeSaveIsolation.CreateTestDirectory("supported-picker");
        var previousDirectory = PersistanceManager.SaveDirectory;
        const string oldName = "Illuria Grey Dwarves navy practice - ready";
        try
        {
            PersistanceManager.SaveDirectory = directory;
            var path = Path.Combine(directory, "WISM8.SAV");
            File.WriteAllText(path, JsonConvert.SerializeObject(new { DisplayName = oldName }));
            var original = File.ReadAllBytes(path);
            var picker = unity.SaveLoadPicker;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                picker.Initialize(unity, true);
                yield return null;
                AssertPickerTextBindings(picker.transform);
                var field = picker.transform.Find("Filename8").GetComponent<InputField>();
                Assert.That(field.text, Is.EqualTo(oldName), "Opening Save must not silently shorten an existing name.");
                AssertCompletePickerName(field, oldName);
                picker.SetCurrentItem(7);
                var narrow = picker.transform.Find("Filename1").GetComponent<InputField>();
                int normalSize = narrow.textComponent.fontSize;
                Assert.That(narrow.characterLimit, Is.EqualTo(32));
                narrow.text = new string('W', 32);
                AssertCompletePickerName(narrow, new string('W', 32));
                Assert.That(narrow.textComponent.fontSize, Is.LessThan(normalSize));
                narrow.text = "Short";
                Assert.That(narrow.textComponent.fontSize, Is.EqualTo(normalSize));
                picker.Cancel();
                Assert.That(File.ReadAllBytes(path), Is.EqualTo(original));
            }
        }
        finally
        {
            unity.SaveLoadPicker.Cancel();
            PersistanceManager.SaveDirectory = previousDirectory;
        }
    }

    private static void AssertPickerTextBindings(Transform picker)
    {
        for (int slot = 1; slot <= 8; slot++)
        {
            var row = picker.Find("Filename" + slot);
            Assert.That(row, Is.Not.Null, "Missing filename row " + slot);
            var field = row.GetComponent<InputField>();
            Assert.That(field, Is.Not.Null, "Missing input field for slot " + slot);
            Assert.That(field.textComponent, Is.Not.Null, "Unbound input text for slot " + slot);
            var label = row.Find("Text");
            Assert.That(label, Is.Not.Null, "Missing text child for slot " + slot);
            Assert.That(field.textComponent, Is.SameAs(label.GetComponent<Text>()),
                "Slot " + slot + " must bind its own Text child, not another row or placeholder.");
            var placeholder = row.Find("Placeholder");
            Assert.That(placeholder, Is.Not.Null, "Missing placeholder child for slot " + slot);
            var placeholderText = placeholder.GetComponent<Text>();
            Assert.That(field.placeholder, Is.SameAs(placeholderText),
                "Slot " + slot + " must bind its own placeholder so the field can hide it behind a name.");
            field.ForceLabelUpdate();
            if (!string.IsNullOrEmpty(field.text))
                Assert.That(placeholderText.enabled, Is.False, "Slot " + slot + " placeholder must not overlap its name.");
        }
    }

    private static void AssertCompletePickerName(InputField field, string expected)
    {
        field.ForceLabelUpdate();
        var text = field.textComponent;
        float width = text.cachedTextGeneratorForLayout.GetPreferredWidth(expected,
            text.GetGenerationSettings(Vector2.zero)) / text.pixelsPerUnit;
        Assert.That(width, Is.LessThanOrEqualTo(((RectTransform)text.transform).rect.width + 0.1f));
        Assert.That(text.text, Is.EqualTo(expected), "The displayed window must contain the complete name.");
    }
}
