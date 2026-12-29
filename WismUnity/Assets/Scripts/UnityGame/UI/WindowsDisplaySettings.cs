using System;
using System.Collections.Generic;
using System.Linq;
#if UNITY_STANDALONE_WIN
using System.Runtime.InteropServices;
#endif
using UnityEngine;
using UnityEngine.UI;

namespace Assets.Scripts.UI
{
    public sealed class WindowsDisplaySettings
    {
        private const string Key = "Display.Windows.v1";
        private readonly List<Vector2Int> sizes;
        private int index;
        public bool Windowed { get; private set; }
        public Vector2Int Size => sizes[index];
        public bool CanCycle => sizes.Count > 1;
        public string Preference => Encode(Size, Windowed);

        private static string Encode(Vector2Int size, bool windowed) =>
            (windowed ? "W:" : "F:") + size.x + "x" + size.y;

        public WindowsDisplaySettings(Vector2Int desktop, IEnumerable<Vector2Int> supported, string preference)
        {
            // The desktop remains usable in borderless mode even with an empty mode list.
            sizes = new List<Vector2Int> { desktop };
            sizes.AddRange(supported.Where(s => s.x > 0 && s.y > 0 && s.x <= desktop.x && s.y <= desktop.y && s != desktop)
                .Distinct().OrderByDescending(s => s.x).ThenByDescending(s => s.y));

            // Only accept a complete, currently supported pair. A stale window size
            // must not leave the player in a window larger than the new display.
            for (int i = 0; i < sizes.Count; i++)
            {
                bool windowed = preference == Encode(sizes[i], true);
                if (!windowed && preference != Encode(sizes[i], false)) continue;
                Windowed = windowed;
                index = i;
                break;
            }
        }

        public static bool HasDisplayOverride(IEnumerable<string> args) =>
            args.Any(arg => arg.Equals("-screen-width", StringComparison.OrdinalIgnoreCase) ||
                            arg.Equals("-screen-height", StringComparison.OrdinalIgnoreCase) ||
                            arg.Equals("-screen-fullscreen", StringComparison.OrdinalIgnoreCase) ||
                            arg.Equals("-window-mode", StringComparison.OrdinalIgnoreCase) ||
                            arg.Equals("-popupwindow", StringComparison.OrdinalIgnoreCase));

        private static WindowsDisplaySettings Read(string preference)
        {
            var monitor = Screen.mainWindowDisplayInfo;
            var desktop = new Vector2Int(monitor.width, monitor.height);
            if (desktop.x <= 0 || desktop.y <= 0)
            {
                var current = Screen.currentResolution;
                desktop = new Vector2Int(current.width, current.height);
            }
            if (desktop.x <= 0 || desktop.y <= 0) return null;
            return new WindowsDisplaySettings(desktop,
                Screen.resolutions.Select(r => new Vector2Int(r.width, r.height)), preference);
        }

#if UNITY_STANDALONE_WIN
        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll")]
        private static extern IntPtr GetThreadDesktop(uint threadId);

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern bool GetUserObjectInformationW(IntPtr handle, int index, out int value,
            uint length, out uint needed);
#endif

        private static bool InactiveDesktop()
        {
#if UNITY_STANDALONE_WIN
            // Unity can report focus on an inactive Windows desktop. Switching
            // modes there can terminate the player before the first scene loads.
            const int UOI_IO = 6;
            var desktop = GetThreadDesktop(GetCurrentThreadId());
            return desktop != IntPtr.Zero &&
                   GetUserObjectInformationW(desktop, UOI_IO, out int active, sizeof(int), out _) &&
                   active == 0;
#else
            return false;
#endif
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Launch()
        {
            if (Application.platform != RuntimePlatform.WindowsPlayer || Application.isBatchMode ||
                HasDisplayOverride(Environment.GetCommandLineArgs()) || InactiveDesktop()) return;

            Read(PlayerPrefs.GetString(Key, ""))?.SetResolution();
        }

        private void SetResolution()
        {
            Screen.SetResolution(Size.x, Size.y, Windowed ? FullScreenMode.Windowed : FullScreenMode.FullScreenWindow);
        }

        private static WindowsDisplaySettings Apply(string preference)
        {
            // Recheck in case the window moved to another monitor while the menu was open.
            if (InactiveDesktop()) return Current();
            var choice = Read(preference);
            if (choice == null) return null;
            choice.SetResolution();
            if (choice.Preference != preference) return choice;
            PlayerPrefs.SetString(Key, preference);
            PlayerPrefs.Save();
            return choice;
        }

        private static WindowsDisplaySettings Current()
        {
            bool windowed = !Screen.fullScreen;
            var current = Read(Encode(new Vector2Int(Screen.width, Screen.height), windowed));
            // A manually resized window may not match an enumerated size.
            if (current != null) current.Windowed = windowed;
            return current;
        }

        public static Action Connect(Button mode, Button resolution, Button apply) =>
            Connect(mode, resolution, apply, Current, Apply);

        public static Action Connect(Button mode, Button resolution, Button apply,
            Func<WindowsDisplaySettings> current, Func<string, WindowsDisplaySettings> commit)
        {
            WindowsDisplaySettings selection = null;
            void Refresh(WindowsDisplaySettings value)
            {
                selection = value;
                mode.interactable = apply.interactable = selection != null;
                resolution.interactable = selection != null && selection.CanCycle;
                selection?.Show(mode, resolution);
            }

            mode.onClick.AddListener(() => selection?.ToggleMode(mode, resolution));
            resolution.onClick.AddListener(() => selection?.NextSize(mode, resolution));
            apply.onClick.AddListener(() => { if (selection != null) Refresh(commit(selection.Preference)); });
            return () => Refresh(current());
        }

        private void Show(Button mode, Button resolution)
        {
            mode.GetComponentInChildren<Text>(true).text = Windowed ? "Mode: Windowed" : "Mode: Fullscreen";
            resolution.GetComponentInChildren<Text>(true).text = $"{Size.x} x {Size.y}" + (CanCycle ? "  >" : "");
        }

        private void ToggleMode(Button mode, Button resolution)
        {
            Windowed = !Windowed;
            Show(mode, resolution);
        }

        private void NextSize(Button mode, Button resolution)
        {
            index = (index + 1) % sizes.Count;
            Show(mode, resolution);
        }
    }
}
