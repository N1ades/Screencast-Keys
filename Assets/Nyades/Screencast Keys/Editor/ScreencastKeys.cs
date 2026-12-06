using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Nyades.ScreencastKeys
{
    [InitializeOnLoad]
    internal static class ScreencastKeys
    {
        private const string MenuPath = "Tools/Nyades/Screencast Keys";
        private const string GameOverlayName = "nyades-screencast-keys";
        private const int HistoryLimit = 4;
        private const double DisplaySeconds = 3;
        private const float BadgePadding = 12;
        private const float MouseIconSize = 24;
        private const float ScrollArrowWidth = 16;

        private enum MouseGlyph { None, Left, Right, Middle, WheelUp, WheelDown }

        // Unity 2022.3 populates this event before shortcuts or editor controls handle it.
        private const BindingFlags PrivateStatic = BindingFlags.Static | BindingFlags.NonPublic;
        private static readonly FieldInfo BeforeEvent =
            typeof(GUIUtility).GetField("beforeEventProcessed", PrivateStatic);
        private static readonly Event InputEvent =
            typeof(GUIUtility).GetField("m_Event", PrivateStatic)?.GetValue(null) as Event;

        private static readonly List<(GUIContent Label, MouseGlyph Glyph, double Expires, bool RightMousePrefix, int Count)> History = new();
        private static readonly HashSet<KeyCode> Held = new();
        private static readonly HashSet<KeyCode> HeldCommandKeys = new();
        private static readonly string Preference = "Nyades.ScreencastKeys.Enabled." + Application.dataPath;
        private static readonly Type GameViewType = typeof(EditorWindow).Assembly.GetType("UnityEditor.GameView");
        private static bool enabled;
        private static bool rightMouseHeld;
        private static GUIStyle labelStyle;

        static ScreencastKeys()
        {
            if (EditorPrefs.GetBool(Preference))
                SetEnabled(true);
        }

        [MenuItem(MenuPath)]
        private static void Toggle()
        {
            if (SetEnabled(!enabled))
                EditorPrefs.SetBool(Preference, enabled);
        }

        [MenuItem(MenuPath, true)]
        private static bool ValidateMenu()
        {
            Menu.SetChecked(MenuPath, enabled);
            return true;
        }

        internal static bool SetEnabled(bool value)
        {
            if (enabled == value)
                return true;

            if (BeforeEvent?.FieldType != typeof(Action<EventType, KeyCode>) || InputEvent == null)
            {
                Debug.LogWarning("Screencast Keys requires the Unity 2022.3 editor event API.");
                return false;
            }

            var callbacks = (Action<EventType, KeyCode>)BeforeEvent.GetValue(null);
            if (value)
            {
                BeforeEvent.SetValue(null, callbacks + OnInput);
                EditorApplication.focusChanged += OnFocusChanged;
                EditorApplication.update += ExpireHistory;
                EditorApplication.playModeStateChanged += OnPlayModeChanged;
                SceneView.duringSceneGui += DrawSceneView;
                AssemblyReloadEvents.beforeAssemblyReload += Detach;
            }
            else
            {
                BeforeEvent.SetValue(null, callbacks - OnInput);
                EditorApplication.focusChanged -= OnFocusChanged;
                EditorApplication.update -= ExpireHistory;
                EditorApplication.playModeStateChanged -= OnPlayModeChanged;
                SceneView.duringSceneGui -= DrawSceneView;
                AssemblyReloadEvents.beforeAssemblyReload -= Detach;
                OnFocusChanged(false);
                UpdateGameOverlays(false);
                labelStyle = null;
            }

            enabled = value;
            return true;
        }

        private static void Detach() => SetEnabled(false);

        private static void OnPlayModeChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingPlayMode)
                UpdateGameOverlays(false);
        }

        private static void RepaintViews()
        {
            SceneView.RepaintAll();
            if (EditorApplication.isPlaying)
                UpdateGameOverlays(true);
        }

        private static void UpdateGameOverlays(bool showDuringPlay)
        {
            if (GameViewType == null)
                return;

            foreach (EditorWindow view in Resources.FindObjectsOfTypeAll(GameViewType))
            {
                VisualElement root = view.rootVisualElement;
                var layer = root.Q<IMGUIContainer>(GameOverlayName);
                if (!showDuringPlay)
                {
                    layer?.RemoveFromHierarchy();
                    continue;
                }

                if (layer == null && History.Count > 0)
                {
                    layer = new IMGUIContainer
                    {
                        name = GameOverlayName,
                        pickingMode = PickingMode.Ignore,
                        focusable = false
                    };
                    layer.StretchToParentSize();
                    layer.onGUIHandler = () => DrawBadges(layer.contentRect.width, layer.contentRect.height - 16);
                    root.Add(layer);
                }

                layer?.MarkDirtyRepaint();
            }
        }

        private static void OnFocusChanged(bool hasFocus)
        {
            if (hasFocus)
                return;

            Held.Clear();
            HeldCommandKeys.Clear();
            rightMouseHeld = false;
            if (History.Count == 0)
                return;

            History.Clear();
            RepaintViews();
        }

        private static void OnInput(EventType type, KeyCode key)
        {
            switch (type)
            {
                case EventType.KeyUp:
                    Held.Remove(key);
                    HeldCommandKeys.Remove(key);
                    break;
                case EventType.KeyDown:
                    if (IsCommandKey(key))
                    {
                        HeldCommandKeys.Add(key);
                        break;
                    }
                    if (key != KeyCode.None && !IsModifier(key) && Held.Add(key))
                        Show(KeyName(key, InputEvent.character, InputEvent.modifiers));
                    break;
                case EventType.MouseMove:
                    rightMouseHeld = false;
                    break;
                case EventType.MouseUp:
                    if (InputEvent.button == 1)
                        rightMouseHeld = false;
                    break;
                case EventType.MouseDown:
                    if (InputEvent.button == 1)
                        rightMouseHeld = true;
                    var (name, glyph) = InputEvent.button switch
                    {
                        0 => ("Left Mouse", MouseGlyph.Left),
                        1 => ("Right Mouse", MouseGlyph.Right),
                        2 => ("Middle Mouse", MouseGlyph.Middle),
                        _ => ("Mouse " + (InputEvent.button + 1), MouseGlyph.None)
                    };
                    Show(name, glyph);
                    break;
                case EventType.ScrollWheel:
                    Vector2 delta = InputEvent.delta;
                    // Unity can route a Shift-modified wheel event to the horizontal axis.
                    float vertical = delta.y == 0 && InputEvent.shift ? delta.x : delta.y;
                    if (vertical < 0)
                        Show("Wheel Up", MouseGlyph.WheelUp);
                    else if (vertical > 0)
                        Show("Wheel Down", MouseGlyph.WheelDown);
                    break;
            }
        }

        private static void Show(string name, MouseGlyph glyph = MouseGlyph.None)
        {
            bool rightMousePrefix = rightMouseHeld && glyph != MouseGlyph.Right;
            string modifiers = ModifierPrefix(InputEvent.modifiers, Application.platform, HeldCommandKeys.Count > 0);
            string description = (rightMousePrefix ? "Right Mouse + " : "") + modifiers + name;
            double now = EditorApplication.timeSinceStartup;
            double expires = now + DisplaySeconds;
            if (History.Count > 0)
            {
                var latest = History[^1];
                if (latest.Expires > now && latest.Label.tooltip == description)
                {
                    latest.Expires = expires;
                    latest.Count++;
                    History[^1] = latest;
                    RepaintViews();
                    return;
                }
            }

            while (History.Count >= HistoryLimit)
                History.RemoveAt(0);

            string caption = glyph == MouseGlyph.None ? modifiers + name : modifiers;
            if (rightMousePrefix)
                caption = "+ " + caption;
            var label = new GUIContent(caption.TrimEnd(), description);
            History.Add((label, glyph, expires, rightMousePrefix, 1));
            RepaintViews();
        }

        private static bool IsScroll(MouseGlyph glyph) => glyph is MouseGlyph.WheelUp or MouseGlyph.WheelDown;

        private static bool IsCommandKey(KeyCode key) => key is
            KeyCode.LeftCommand or KeyCode.RightCommand or KeyCode.LeftWindows or KeyCode.RightWindows;

        private static bool IsModifier(KeyCode key) => IsCommandKey(key) || key is
            KeyCode.LeftControl or KeyCode.RightControl or KeyCode.LeftShift or KeyCode.RightShift or
            KeyCode.LeftAlt or KeyCode.RightAlt or KeyCode.AltGr;

        internal static string KeyName(KeyCode key, char character = '\0', EventModifiers modifiers = EventModifiers.None)
        {
            if (key is >= KeyCode.A and <= KeyCode.Z)
                return ((char)('A' + (key - KeyCode.A))).ToString();

            if (key is >= KeyCode.Alpha0 and <= KeyCode.Alpha9)
                return ((int)key - (int)KeyCode.Alpha0).ToString();

            if (key is >= KeyCode.Exclaim and <= KeyCode.Tilde)
            {
                bool unmodified = (modifiers & (EventModifiers.Control | EventModifiers.Alt | EventModifiers.Shift | EventModifiers.Command)) == 0
                    && HeldCommandKeys.Count == 0;
                if (unmodified && IsPrintableSymbol(character))
                    return character.ToString();
                return ((char)key).ToString();
            }

            return key switch
            {
                >= KeyCode.Keypad0 and <= KeyCode.Keypad9 => "Numpad " + ((int)key - (int)KeyCode.Keypad0),
                KeyCode.KeypadPeriod => "Numpad .",
                KeyCode.KeypadDivide => "Numpad /",
                KeyCode.KeypadMultiply => "Numpad *",
                KeyCode.KeypadMinus => "Numpad -",
                KeyCode.KeypadPlus => "Numpad +",
                KeyCode.KeypadEquals => "Numpad =",
                KeyCode.KeypadEnter => "Numpad Enter",
                KeyCode.Return => "Enter",
                KeyCode.Escape => "Esc",
                KeyCode.LeftArrow => "Left Arrow",
                KeyCode.RightArrow => "Right Arrow",
                KeyCode.UpArrow => "Up Arrow",
                KeyCode.DownArrow => "Down Arrow",
                KeyCode.PageUp => "Page Up",
                KeyCode.PageDown => "Page Down",
                KeyCode.CapsLock => "Caps Lock",
                KeyCode.Numlock => "Num Lock",
                KeyCode.ScrollLock => "Scroll Lock",
                KeyCode.Print => "Print Screen",
                _ => key.ToString()
            };
        }

        private static bool IsPrintableSymbol(char ch) =>
            ch == '¥' || (ch is >= '!' and <= '~' && !char.IsLetterOrDigit(ch));

        internal static string ModifierPrefix(EventModifiers modifiers, RuntimePlatform platform, bool commandKeyHeld = false)
        {
            bool command = (modifiers & EventModifiers.Command) != 0 || commandKeyHeld;
            bool control = (modifiers & EventModifiers.Control) != 0;
            bool alt = (modifiers & EventModifiers.Alt) != 0;
            bool shift = (modifiers & EventModifiers.Shift) != 0;

            if (platform == RuntimePlatform.OSXEditor)
            {
                string mac = "";
                if (control) mac += "Ctrl + ";
                if (alt) mac += "Option + ";
                if (shift) mac += "Shift + ";
                if (command) mac += "Cmd + ";
                return mac;
            }

            string prefix = "";
            if (command) prefix += platform == RuntimePlatform.LinuxEditor ? "Super + " : "Win + ";
            if (control) prefix += "Ctrl + ";
            if (alt) prefix += "Alt + ";
            if (shift) prefix += "Shift + ";
            return prefix;
        }

        private static void ExpireHistory()
        {
            double now = EditorApplication.timeSinceStartup;
            int expired = 0;
            while (expired < History.Count && History[expired].Expires <= now)
                expired++;

            if (expired == 0)
                return;

            History.RemoveRange(0, expired);
            RepaintViews();
        }

        private static void DrawSceneView(SceneView view)
        {
            if (History.Count == 0 || Event.current.type != EventType.Repaint)
                return;

            Handles.BeginGUI();
            try
            {
                DrawBadges(view.position.width, view.position.height - 42);
            }
            finally
            {
                Handles.EndGUI();
            }
        }

        private static void DrawBadges(float viewWidth, float bottom)
        {
            if (History.Count == 0 || Event.current.type != EventType.Repaint)
                return;

            labelStyle ??= new GUIStyle(EditorStyles.boldLabel)
            {
                alignment = TextAnchor.MiddleLeft,
                clipping = TextClipping.Clip,
                fontSize = 15,
                padding = new RectOffset((int)BadgePadding, 0, 0, 0)
            };

            // Match the editor tab colors in Unity's light and dark themes.
            bool dark = EditorGUIUtility.isProSkin;
            Color background = dark ? new Color32(53, 53, 53, 255) : new Color32(182, 182, 182, 255);
            Color foreground = dark ? new Color32(189, 189, 189, 255) : new Color32(9, 9, 9, 255);
            labelStyle.normal.textColor = foreground;

            const float margin = 16;
            const float height = 30;
            const float gap = 5;
            float width = viewWidth - 2 * margin;
            if (width < BadgePadding * 2 + MouseIconSize + ScrollArrowWidth)
                return;

            for (int i = History.Count - 1; i >= 0 && bottom > height + margin; i--)
            {
                var (label, glyph, _, rightMousePrefix, count) = History[i];
                var countLabel = count > 1 ? new GUIContent($"x{count}") : GUIContent.none;
                float countWidth = count > 1 ? labelStyle.CalcSize(countLabel).x : 0;
                Texture2D arrow = glyph switch
                {
                    MouseGlyph.WheelUp => Icons.Up,
                    MouseGlyph.WheelDown => Icons.Down,
                    _ => null
                };
                float prefixWidth = rightMousePrefix ? MouseIconSize : 0;
                float iconWidth = glyph == MouseGlyph.None ? 0 : MouseIconSize;
                if (arrow)
                    iconWidth += ScrollArrowWidth;

                if ((prefixWidth + iconWidth > 0 && !Icons.Mouse) || (IsScroll(glyph) && !arrow) ||
                    width < 2 * BadgePadding + prefixWidth + iconWidth + countWidth + (rightMousePrefix ? 20 : 0))
                {
                    label = new GUIContent(label.tooltip);
                    prefixWidth = 0;
                    iconWidth = 0;
                }

                bool hasCaption = label.text.Length != 0;
                float textWidth = hasCaption ? labelStyle.CalcSize(label).x - BadgePadding : 0;
                float iconGap = hasCaption && iconWidth > 0 ? 6 : 0;
                float badgeWidth = BadgePadding * 2 + prefixWidth + textWidth + iconGap + iconWidth + countWidth;
                var rect = new Rect(margin, bottom - height, Mathf.Min(width, badgeWidth), height);
                DrawRounded(rect, background, 4);
                var caption = rect;
                caption.xMin += prefixWidth;
                caption.xMax -= BadgePadding + iconWidth + iconGap + countWidth;
                GUI.Label(caption, label, labelStyle);

                float iconY = rect.center.y - MouseIconSize / 2;
                if (prefixWidth > 0)
                    DrawMouseGlyph(MouseGlyph.Right, null, rect.x + BadgePadding, iconY, foreground);
                if (iconWidth > 0)
                    DrawMouseGlyph(glyph, arrow, rect.xMax - BadgePadding - countWidth - iconWidth, iconY, foreground);
                if (countWidth > 0)
                    GUI.Label(new Rect(rect.xMax - BadgePadding - countWidth, rect.y, countWidth, height),
                        countLabel, labelStyle);

                bottom -= height + gap;
            }
        }

        private static void DrawMouseGlyph(MouseGlyph glyph, Texture2D arrow, float x, float y,
            Color foreground)
        {
            GUI.DrawTexture(new Rect(x, y, MouseIconSize, MouseIconSize), Icons.Mouse,
                ScaleMode.ScaleToFit, true, 0, foreground, 0, 0);

            if (arrow)
            {
                GUI.DrawTexture(new Rect(x + MouseIconSize, y + 4, ScrollArrowWidth, ScrollArrowWidth),
                    arrow, ScaleMode.ScaleToFit, true, 0, Color.white, 0, 0);
                return;
            }

            if (glyph == MouseGlyph.Middle)
            {
                DrawRounded(new Rect(x + 10.25f, y + 4.5f, 3.5f, 5), Color.white, 1);
                return;
            }

            // The masks share the mouse outline's viewbox and fill each button's interior.
            if (Icons.Pressed)
            {
                float maskX = glyph == MouseGlyph.Left ? 0 : .5f;
                GUI.DrawTextureWithTexCoords(new Rect(x, y, MouseIconSize, MouseIconSize),
                    Icons.Pressed, new Rect(maskX, 0, .5f, 1), true);
            }
        }

        private static void DrawRounded(Rect rect, Color color, float radius) =>
            GUI.DrawTexture(rect, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0, color, 0, radius);

        private static class Icons
        {
            private static Texture2D mouse;
            private static Texture2D pressed;
            private static Texture2D up;
            private static Texture2D down;

            internal static Texture2D Mouse => mouse ? mouse : mouse = Load("5c6e6ef07aac46a28c8f54c7c22868eb");
            internal static Texture2D Pressed => pressed ? pressed : pressed = Load("dcaad6e3febd443f892b8f0bfd37a3b0");
            internal static Texture2D Up => up ? up : up = Load("dcb341ad64114830aed2e5e646d28f7d");
            internal static Texture2D Down => down ? down : down = Load("810cb07d25044d43911367231a0bec0a");

            private static Texture2D Load(string guid) =>
                AssetDatabase.LoadAssetAtPath<Texture2D>(AssetDatabase.GUIDToAssetPath(guid));
        }
    }
}
