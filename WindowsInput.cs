using System;
using System.Runtime.InteropServices;
using System.Text;

namespace LayoutSwitcher
{
    internal static class WindowsInput
    {
        public const int EnglishLayout = 0x04090409;
        public const int RussianLayout = 0x04190419;
        public const int SelectionLimit = 1024;
        public const uint ReplacementMarker = 0x4C535752;
        private const uint KeyUp = 0x0002;
        private const uint UnicodeKey = 0x0004;

        internal enum Replacement { Skipped, Partial, Complete }

        internal struct Focus
        {
            public IntPtr Window;
            public IntPtr Target;
            public uint Thread;
            public uint Process;

            public bool IsValid { get { return Target != IntPtr.Zero; } }

            public bool SameTarget(Focus other)
            {
                return Window == other.Window && Target == other.Target && Thread == other.Thread && Process == other.Process;
            }
        }

        public static Focus ReadFocus()
        {
            IntPtr window = GetForegroundWindow();
            if (window == IntPtr.Zero)
                return new Focus();

            uint process;
            uint thread = GetWindowThreadProcessId(window, out process);
            var info = new GuiThreadInfo { Size = Marshal.SizeOf(typeof(GuiThreadInfo)) };
            if (thread == 0 || !GetGUIThreadInfo(thread, ref info) || (info.Flags & 0x1E) != 0 || info.Focus == IntPtr.Zero)
                return new Focus();

            thread = GetWindowThreadProcessId(info.Focus, out process);
            return new Focus { Window = window, Target = info.Focus, Thread = thread, Process = process };
        }

        // null means the window is not a standard Win32 text field and needs UI Automation.
        public static bool? IsNativeEditable(Focus focus)
        {
            string windowClass = ReadClass(focus.Target);
            if (!IsPlainEdit(windowClass) &&
                !windowClass.StartsWith("RichEdit", StringComparison.OrdinalIgnoreCase) &&
                !windowClass.StartsWith("WindowsForms10.RichEdit", StringComparison.OrdinalIgnoreCase))
                return null;

            const int passwordOrReadOnly = 0x20 | 0x800;
            return IsWindowEnabled(focus.Target) && (GetWindowLong(focus.Target, -16) & passwordOrReadOnly) == 0;
        }

        private static string ReadClass(IntPtr window)
        {
            var name = new StringBuilder(128);
            GetClassName(window, name, name.Capacity);
            return name.ToString();
        }

        private static bool IsPlainEdit(string windowClass)
        {
            return windowClass.Equals("Edit", StringComparison.OrdinalIgnoreCase) ||
                windowClass.StartsWith("WindowsForms10.EDIT.", StringComparison.OrdinalIgnoreCase);
        }

        public static bool UsesNativeText(Focus focus)
        {
            return IsPlainEdit(ReadClass(focus.Target));
        }

        public static string ReadNativeText(Focus focus, int beforeCaret)
        {
            const uint getSelection = 0xB0;
            const uint abortIfHung = 0x0002;
            UIntPtr range;
            if (!focus.SameTarget(ReadFocus()) || IsNativeEditable(focus) != true ||
                SendMessageTimeout(focus.Target, getSelection, IntPtr.Zero, IntPtr.Zero, abortIfHung, 50, out range) == IntPtr.Zero ||
                range.ToUInt64() >= uint.MaxValue)
                return null;

            int start = (int)(range.ToUInt64() & 0xFFFF);
            int end = (int)(range.ToUInt64() >> 16);
            int length = beforeCaret > 0 ? beforeCaret : end - start;
            if (length <= 0 || length > SelectionLimit || length > end || (beforeCaret > 0 && start != end))
                return null;

            var buffer = new StringBuilder(end + 1);
            UIntPtr copied, currentRange;
            if (IsNativeEditable(focus) != true ||
                SendMessageTimeout(focus.Target, 0x000D, (IntPtr)buffer.Capacity, buffer, abortIfHung, 50, out copied) == IntPtr.Zero ||
                buffer.Length < end || SendMessageTimeout(focus.Target, getSelection, IntPtr.Zero, IntPtr.Zero, abortIfHung, 50, out currentRange) == IntPtr.Zero ||
                currentRange != range || IsNativeEditable(focus) != true || !focus.SameTarget(ReadFocus()))
                return null;

            return buffer.ToString(end - length, length);
        }

        public static IntPtr FindLayout(int value)
        {
            int count = GetKeyboardLayoutList(0, null);
            if (count <= 0)
                return IntPtr.Zero;

            var layouts = new IntPtr[count];
            int read = GetKeyboardLayoutList(count, layouts);
            for (int i = 0; i < read; i++)
            {
                if (LayoutValue(layouts[i]) == value)
                    return layouts[i];
            }
            return IntPtr.Zero;
        }

        public static int LayoutValue(IntPtr layout)
        {
            return unchecked((int)layout.ToInt64());
        }

        public static bool IsModifier(uint key)
        {
            return (key >= 0x10 && key <= 0x12) || key == 0x5B || key == 0x5C || (key >= 0xA0 && key <= 0xA5);
        }

        public static Replacement Replace(Focus originalFocus, IntPtr originalLayout, IntPtr targetLayout, int erase, string text,
            ushort finishingKey, bool extendedKey = false)
        {
            var inputs = new Input[2 * (erase + text.Length + (finishingKey != 0 ? 1 : 0))];
            int index = 0;
            for (int i = 0; i < erase; i++)
                AddKey(inputs, ref index, 0x08, 0, 0);
            foreach (char character in text)
                AddKey(inputs, ref index, 0, character, UnicodeKey);
            if (finishingKey != 0)
                AddKey(inputs, ref index, finishingKey, 0, extendedKey ? 0x0001u : 0);

            if (!originalFocus.SameTarget(ReadFocus()) || GetKeyboardLayout(originalFocus.Thread) != originalLayout)
                return Replacement.Skipped;

            uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(Input)));
            if (sent == 0)
                return Replacement.Skipped;
            if (sent != inputs.Length)
                return Replacement.Partial;

            if (originalLayout != targetLayout)
                RequestLayout(originalFocus, targetLayout);
            return Replacement.Complete;
        }

        public static void RequestLayout(Focus focus, IntPtr layout)
        {
            if (layout != IntPtr.Zero && focus.SameTarget(ReadFocus()) && GetKeyboardLayout(focus.Thread) != layout)
                PostMessage(focus.Target, 0x0050, IntPtr.Zero, layout);
        }

        private static void AddKey(Input[] inputs, ref int index, ushort key, ushort scan, uint flags)
        {
            var input = new Input { Type = 1 };
            input.Data.Keyboard = new KeyboardInput
            {
                Key = key, Scan = scan, Flags = flags, ExtraInfo = new UIntPtr(ReplacementMarker)
            };
            inputs[index++] = input;
            input.Data.Keyboard.Flags |= KeyUp;
            inputs[index++] = input;
        }

        internal delegate IntPtr Hook(int code, IntPtr message, IntPtr data);

        [StructLayout(LayoutKind.Sequential)]
        internal struct KeyboardEvent
        {
            public uint Key, Scan, Flags, Time;
            public UIntPtr ExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct GuiThreadInfo
        {
            public int Size;
            public uint Flags;
            public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret;
            public int Left, Top, Right, Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Input
        {
            public uint Type;
            public InputData Data;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputData
        {
            [FieldOffset(0)] public KeyboardInput Keyboard;
            [FieldOffset(0)] public MouseInput Mouse;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KeyboardInput
        {
            public ushort Key, Scan;
            public uint Flags, Time;
            public UIntPtr ExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MouseInput
        {
            public int X, Y;
            public uint Data, Flags, Time;
            public UIntPtr ExtraInfo;
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread, ref GuiThreadInfo info);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr window);
        [DllImport("user32.dll")] private static extern uint SendInput(uint count, Input[] inputs, int size);
        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")] private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out UIntPtr result);
        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, StringBuilder lParam, uint flags, uint timeout, out UIntPtr result);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern int GetKeyboardLayoutList(int count, [Out] IntPtr[] layouts);
        [DllImport("user32.dll")] public static extern IntPtr GetKeyboardLayout(uint thread);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] public static extern short GetKeyState(int key);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int ToUnicodeEx(uint key, uint scan, byte[] state, StringBuilder text, int length, uint flags, IntPtr layout);
        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern IntPtr SetWindowsHookEx(int type, Hook hook, IntPtr module, uint thread);
        [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr handle);
        [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr handle, int code, IntPtr message, IntPtr data);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string name);
    }
}
