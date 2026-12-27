using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

// Unity calls Reset in the editor when a component is added or reset from its menu.
// That must never destroy scene objects.
public sealed class ItemManagerEditorResetTests
{
    [Test]
    public void EditorResetDestroysNothing()
    {
        var type = AppDomain.CurrentDomain.GetAssemblies()
            .Select(assembly => assembly.GetType("Assets.Scripts.Managers.ItemManager")).First(found => found != null);
        var root = new GameObject("ItemManagerEditorReset");
        var child = new GameObject("Child");
        child.transform.SetParent(root.transform, false);
        try
        {
            var component = root.AddComponent(type);
            var field = type.GetField("itemGameObjects", BindingFlags.Instance | BindingFlags.NonPublic);
            var artifact = field.FieldType.GetGenericArguments()[0];
            var info = artifact.GetConstructors().Single().GetParameters().Single().ParameterType;
            var icons = (IDictionary)field.GetValue(component);
            icons.Add(Activator.CreateInstance(artifact, Activator.CreateInstance(info)), child);
            type.GetMethod("Reset").Invoke(component, null);
            Assert.That(child != null, Is.True);
            Assert.That(icons.Count, Is.Zero);
            LogAssert.NoUnexpectedReceived();
        }
        finally { UnityEngine.Object.DestroyImmediate(root); }
    }
}
