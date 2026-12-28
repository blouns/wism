#if UNITY_EDITOR
using System.Collections.Generic;
using System.Linq;
using UnityEditor;

namespace Assets.Scripts.Editors
{
    internal static class WorldMarkerPicker
    {
        // Keep an unknown saved ID visible until the author chooses a replacement.
        public static void Draw(SerializedObject target, string field, string[] names, HashSet<string> used)
        {
            target.Update();
            var id = target.FindProperty(field);
            var choices = names.Where(n => !used.Contains(n)).OrderBy(n => n, System.StringComparer.Ordinal).ToList();
            var index = choices.IndexOf(id.stringValue);
            if (index < 0)
            {
                EditorGUILayout.HelpBox("Choose an unused identifier from this world.", MessageType.Warning);
                choices.Insert(0, id.stringValue);
                index = 0;
            }

            EditorGUI.BeginChangeCheck();
            var selected = EditorGUILayout.Popup(id.displayName, index, choices.ToArray());
            if (!EditorGUI.EndChangeCheck() || selected < 0 || selected >= choices.Count) return;
            id.stringValue = choices[selected];
            target.ApplyModifiedProperties();
        }
    }
}
#endif
