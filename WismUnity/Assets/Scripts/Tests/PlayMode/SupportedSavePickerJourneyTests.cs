using System;
using System.Collections;
using System.IO;
using System.Linq;
using Assets.Scripts.Managers;
using Newtonsoft.Json;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;

public sealed partial class ArmyUiInputTests
{
    [UnityTest]
    public IEnumerator SupportedSavePicker_LongNameSlot8AndRepeatedOpenPreserveSelection()
    {
        var directory = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "WismPlayModeSaves", "SupportedPicker-" + Guid.NewGuid().ToString("N")));
        var previousDirectory = PersistanceManager.SaveDirectory;
        const string longName = "Illuria Grey Dwarves navy practice - ready";
        try
        {
            Directory.CreateDirectory(directory);
            PersistanceManager.SaveDirectory = directory;
            var path = Path.Combine(directory, "WISM8.SAV");
            File.WriteAllText(path, JsonConvert.SerializeObject(new { DisplayName = longName }));
            var original = File.ReadAllBytes(path);
            var picker = unity.SaveLoadPicker;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                picker.Initialize(unity, false);
                yield return null;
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
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [UnityTest]
    public IEnumerator SupportedSavePicker_SaveReopenPreservesOldNameAndRefitsEdits()
    {
        var directory = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "WismPlayModeSaves", "SupportedPicker-" + Guid.NewGuid().ToString("N")));
        var previousDirectory = PersistanceManager.SaveDirectory;
        const string oldName = "Illuria Grey Dwarves navy practice - ready";
        try
        {
            Directory.CreateDirectory(directory);
            PersistanceManager.SaveDirectory = directory;
            var path = Path.Combine(directory, "WISM8.SAV");
            File.WriteAllText(path, JsonConvert.SerializeObject(new { DisplayName = oldName }));
            var original = File.ReadAllBytes(path);
            var picker = unity.SaveLoadPicker;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                picker.Initialize(unity, true);
                yield return null;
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
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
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
