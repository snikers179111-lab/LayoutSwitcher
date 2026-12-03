using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LayoutSwitcher
{
    internal sealed class KeyboardSwitcher : IDisposable
    {
        private const uint FixSelectionKey = 0x52; // R
        private const uint UndoKey = 0x5A; // Z
        private readonly CorrectionEngine correction;
        private readonly AppExclusions exclusions;
        private readonly EditableFocus editable;
        private readonly MinecraftChatDetector minecraft;
        private readonly Timer shortcutTimer;
        private readonly WindowsInput.Hook keyboardCallback;
        private readonly WindowsInput.Hook mouseCallback;
        private readonly IntPtr keyboardHook;
        private readonly IntPtr mouseHook;
        private readonly StringBuilder word = new StringBuilder(48);
        private readonly StringBuilder translatedKey = new StringBuilder(8);
        private readonly byte[] keyState = new byte[256];
        private WindowsInput.Focus lastFocus;
        private object lastField;
        private IntPtr lastLayout;
        private bool skipWord, capsHeld, capsLock, enabled = true;
        private uint swallowedKey;
        private Shortcut shortcut;
        private Undo undo;

        private sealed class Shortcut
        {
            public WindowsInput.Focus Focus;
            public object Field;
            public IntPtr Layout;
            public uint Key;
            public int Started;
        }

        private sealed class Undo
        {
            public WindowsInput.Focus Focus;
            public object Field;
            public IntPtr Layout;
            public string Before, After;
        }

        public KeyboardSwitcher(CorrectionEngine correction, AppExclusions exclusions, MinecraftChatDetector minecraft)
        {
            this.correction = correction;
            this.exclusions = exclusions;
            this.minecraft = minecraft;
            editable = new EditableFocus();
            shortcutTimer = new Timer { Interval = 20 };
            shortcutTimer.Tick += ApplyShortcut;
            capsLock = (WindowsInput.GetKeyState(0x14) & 1) != 0;
            keyboardCallback = OnKeyboard;
            mouseCallback = OnMouse;
            IntPtr module = WindowsInput.GetModuleHandle(null);
            keyboardHook = WindowsInput.SetWindowsHookEx(13, keyboardCallback, module, 0);
            if (keyboardHook == IntPtr.Zero)
            {
                int error = Marshal.GetLastWin32Error();
                Dispose();
                throw new Win32Exception(error);
            }

            mouseHook = WindowsInput.SetWindowsHookEx(14, mouseCallback, module, 0);
            if (mouseHook == IntPtr.Zero)
            {
                int error = Marshal.GetLastWin32Error();
                Dispose();
                throw new Win32Exception(error);
            }

            minecraft.CommandOpened += UseEnglishForCommand;
        }

        public bool Enabled
        {
            get { return enabled; }
            set
            {
                enabled = value;
                DiscardInput(true);
                editable.Invalidate();
                minecraft.InvalidateDraft();
            }
        }

        private IntPtr OnKeyboard(int code, IntPtr message, IntPtr data)
        {
            if (code >= 0)
            {
                try
                {
                    var input = (WindowsInput.KeyboardEvent)Marshal.PtrToStructure(data, typeof(WindowsInput.KeyboardEvent));
                    bool down = (input.Flags & 0x80) == 0;
                    bool opensChat = down && (input.Flags & 0x10) == 0 && minecraft.ObserveKey(input);
                    if (input.Key == 0x14)
                    {
                        if (down && !capsHeld)
                        {
                            capsLock = !capsLock;
                            CancelShortcut();
                            undo = null;
                        }
                        capsHeld = down;
                    }
                    else if ((input.Flags & 0x10) != 0)
                    {
                        if (down && input.ExtraInfo.ToUInt64() != WindowsInput.ReplacementMarker)
                        {
                            DiscardInput(true);
                            editable.Invalidate();
                            minecraft.InvalidateDraft();
                        }
                    }
                    else if (input.Key == swallowedKey && swallowedKey != 0)
                    {
                        if (!down)
                            swallowedKey = 0;
                        return new IntPtr(1);
                    }
                    else if (down && !WindowsInput.IsModifier(input.Key))
                    {
                        if (QueueShortcut(input.Key))
                            return new IntPtr(1);

                        CancelShortcut();
                        undo = null;
                        if (opensChat)
                            ResetWord(false);
                        else if (enabled && HandleKey(input))
                            return new IntPtr(1);
                    }
                }
                catch (Exception)
                {
                    DiscardInput(true);
                    minecraft.InvalidateDraft();
                }
            }
            return WindowsInput.CallNextHookEx(keyboardHook, code, message, data);
        }

        private IntPtr OnMouse(int code, IntPtr message, IntPtr data)
        {
            int kind = message.ToInt32();
            if (code >= 0 && (kind == 0x0201 || kind == 0x0204 || kind == 0x0207 || kind == 0x020B))
            {
                DiscardInput(false);
                editable.Invalidate();
                minecraft.InvalidateDraft();
            }
            return WindowsInput.CallNextHookEx(mouseHook, code, message, data);
        }

        private bool QueueShortcut(uint key)
        {
            if (swallowedKey != 0 || (key != FixSelectionKey && (key != UndoKey || undo == null)) ||
                !IsDown(0x11) || !IsDown(0x12) || IsDown(0x10) || IsDown(0x5B) || IsDown(0x5C))
                return false;

            WindowsInput.Focus focus = WindowsInput.ReadFocus();
            if (!focus.IsValid || exclusions.Contains(focus) || MinecraftChatFrame.ActiveGame() == focus.Window)
                return false;

            object field = editable.ReadIdentity(focus);
            if (field == null || (key == UndoKey && (!focus.SameTarget(undo.Focus) || field != undo.Field)))
                return false;

            IntPtr layout = WindowsInput.GetKeyboardLayout(focus.Thread);
            int current = WindowsInput.LayoutValue(layout);
            if (current != WindowsInput.EnglishLayout && current != WindowsInput.RussianLayout)
                return false;

            shortcut = new Shortcut { Focus = focus, Field = field, Layout = layout, Key = key, Started = Environment.TickCount };
            swallowedKey = key;
            shortcutTimer.Start();
            return true;
        }

        private async void ApplyShortcut(object sender, EventArgs args)
        {
            Shortcut action = shortcut;
            if (action == null || unchecked(Environment.TickCount - action.Started) > 2500)
            {
                CancelShortcut();
                return;
            }
            if (swallowedKey != 0 || ModifiersPressed())
                return;

            shortcutTimer.Stop();
            Undo previous = undo;
            undo = null;
            ResetWord(false);

            if (!IsShortcutTarget(action) || (action.Key == UndoKey && previous == null))
            {
                CancelShortcut();
                return;
            }

            int beforeCaret = action.Key == UndoKey ? previous.After.Length : 0;
            string text = await Task.Run(() => editable.ReadText(action.Focus, action.Field, beforeCaret));
            if (shortcut != action)
                return;

            CancelShortcut();
            if (string.IsNullOrEmpty(text) || ModifiersPressed() || !IsShortcutTarget(action))
                return;

            if (action.Key == UndoKey)
            {
                if (text == previous.After)
                    WindowsInput.Replace(action.Focus, action.Layout, previous.Layout, previous.After.Length, previous.Before, 0x20);
                return;
            }

            int layout;
            string converted = CorrectionEngine.ConvertSelection(text, WindowsInput.LayoutValue(action.Layout), out layout);
            IntPtr target = WindowsInput.FindLayout(layout);
            if (converted != null && target != IntPtr.Zero)
            {
                string normalized = converted.Replace("\r\n", "\r").Replace('\n', '\r');
                WindowsInput.Replace(action.Focus, action.Layout, target, 0, normalized, 0);
            }
        }

        private bool IsShortcutTarget(Shortcut action)
        {
            return action.Focus.SameTarget(WindowsInput.ReadFocus()) && !exclusions.Contains(action.Focus) &&
                WindowsInput.GetKeyboardLayout(action.Focus.Thread) == action.Layout &&
                editable.ReadIdentity(action.Focus) == action.Field;
        }

        private bool HandleKey(WindowsInput.KeyboardEvent input)
        {
            uint key = input.Key;
            bool control = IsDown(0x11);
            bool alt = IsDown(0x12) || (input.Flags & 0x20) != 0;
            bool windows = IsDown(0x5B) || IsDown(0x5C);
            if (control || alt || windows)
            {
                if (key == 0x41 && control && !alt && !windows && !IsDown(0x10))
                {
                    ResetWord(false);
                    return false;
                }
                ResetWord(key != 0x08 && key != 0x09);
                editable.Invalidate();
                return false;
            }

            if (key == 0x09 || key == 0x1B || (key >= 0x21 && key <= 0x2E))
            {
                ResetWord(key != 0x09 && key != 0x1B);
                editable.Invalidate();
                return false;
            }

            var focus = WindowsInput.ReadFocus();
            bool game = focus.IsValid && MinecraftChatFrame.ActiveGame() == focus.Window;
            object field = null;
            if (focus.IsValid && !exclusions.Contains(focus))
                field = game ? minecraft.ReadDraft(focus, key) : editable.ReadIdentity(focus);
            IntPtr layout = focus.IsValid ? WindowsInput.GetKeyboardLayout(focus.Thread) : IntPtr.Zero;
            int layoutValue = WindowsInput.LayoutValue(layout);

            if (!focus.SameTarget(lastFocus) || layout != lastLayout || (lastField != null && field != null && lastField != field))
                ResetWord(false);

            lastFocus = focus;
            lastField = field;
            lastLayout = layout;

            bool endOfWord = key == 0x20 || key == 0x0D;
            if (field == null || (layoutValue != WindowsInput.EnglishLayout && layoutValue != WindowsInput.RussianLayout))
            {
                if (game && field != null)
                    minecraft.InvalidateDraft();
                ResetWord(!endOfWord);
                if (key == 0x0D)
                    editable.Invalidate();
                return false;
            }

            bool shift = IsDown(0x10);
            if (endOfWord)
            {
                string original = !shift && !skipWord ? word.ToString() : string.Empty;
                ResetWord(false);
                bool replaced = original.Length >= 2 && TryAutoCorrect(original, focus, field, layout, input, game);
                if (key == 0x0D)
                    editable.Invalidate();
                return replaced;
            }

            if (key == 0x08)
            {
                if (word.Length > 0)
                    word.Length--;
                return false;
            }

            if (skipWord)
                return false;

            keyState[0x10] = shift ? (byte)0x80 : (byte)0;
            keyState[0x14] = capsLock ? (byte)1 : (byte)0;
            keyState[0x90] = 1;
            translatedKey.Clear();
            int length = WindowsInput.ToUnicodeEx(key, input.Scan, keyState, translatedKey, translatedKey.Capacity, 4, layout);
            if (length == 1 && !char.IsControl(translatedKey[0]) && word.Length < 48)
                word.Append(translatedKey[0]);
            else if (length != 0 || (key >= 0x70 && key <= 0x87) || word.Length >= 48)
                ResetWord(true);

            return false;
        }

        private bool TryAutoCorrect(string original, WindowsInput.Focus focus, object field, IntPtr layout, WindowsInput.KeyboardEvent delimiter, bool game)
        {
            bool russian = WindowsInput.LayoutValue(layout) == WindowsInput.RussianLayout;
            string replacement = correction.Correct(original, russian);
            if (replacement == null)
                return false;

            IntPtr target = WindowsInput.FindLayout(russian ? WindowsInput.EnglishLayout : WindowsInput.RussianLayout);
            if (target == IntPtr.Zero || !(game ? minecraft.ConfirmDraft(focus, field) : editable.Confirm(focus, field)))
                return false;

            bool extended = (delimiter.Flags & 1) != 0;
            var result = WindowsInput.Replace(focus, layout, target, original.Length, replacement, (ushort)delimiter.Key, extended);
            if (game && result == WindowsInput.Replacement.Partial)
                minecraft.InvalidateDraft();
            if (!game && result == WindowsInput.Replacement.Complete && delimiter.Key == 0x20)
                undo = new Undo { Focus = focus, Field = field, Layout = layout, Before = original, After = replacement + " " };
            return result != WindowsInput.Replacement.Skipped;
        }

        private void UseEnglishForCommand(IntPtr window)
        {
            WindowsInput.Focus focus = WindowsInput.ReadFocus();
            if (!enabled || !focus.IsValid || focus.Window != window || focus.Target != window || exclusions.Contains(focus))
                return;

            WindowsInput.RequestLayout(focus, WindowsInput.FindLayout(WindowsInput.EnglishLayout));
        }

        private static bool ModifiersPressed()
        {
            return IsDown(0x10) || IsDown(0x11) || IsDown(0x12) || IsDown(0x5B) || IsDown(0x5C);
        }

        private static bool IsDown(int key)
        {
            return WindowsInput.GetAsyncKeyState(key) < 0;
        }

        private void ResetWord(bool skip)
        {
            word.Clear();
            skipWord = skip;
        }

        private void CancelShortcut()
        {
            if (shortcut == null)
                return;
            shortcut = null;
            shortcutTimer.Stop();
        }

        private void DiscardInput(bool skip)
        {
            CancelShortcut();
            undo = null;
            ResetWord(skip);
        }

        public void Dispose()
        {
            DiscardInput(true);
            minecraft.CommandOpened -= UseEnglishForCommand;
            if (mouseHook != IntPtr.Zero)
                WindowsInput.UnhookWindowsHookEx(mouseHook);
            if (keyboardHook != IntPtr.Zero)
                WindowsInput.UnhookWindowsHookEx(keyboardHook);
            shortcutTimer.Dispose();
            editable.Dispose();
        }
    }
}
