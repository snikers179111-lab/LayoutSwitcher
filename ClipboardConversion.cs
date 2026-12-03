using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LayoutSwitcher
{
    internal static class ClipboardConversion
    {
        public static string ChangeLayout()
        {
            try
            {
                uint version = GetClipboardSequenceNumber();
                string text = Clipboard.GetText(TextDataFormat.UnicodeText);
                if (string.IsNullOrEmpty(text))
                    return "Сначала скопируйте текст.";
                if (text.Length > WindowsInput.SelectionLimit)
                    return "Скопируйте не больше 1024 символов.";

                var focus = WindowsInput.ReadFocus();
                int layout = WindowsInput.LayoutValue(WindowsInput.GetKeyboardLayout(focus.Thread));
                string converted = ConvertText(text, layout);
                if (converted == null)
                    return "Подходящего текста нет. Команды с «/» пропускаются.";

                if (version != GetClipboardSequenceNumber())
                    return "Буфер обмена изменился. Повторите исправление.";

                Clipboard.SetText(converted, TextDataFormat.UnicodeText);
                return "Текст исправлен. Вставьте его с помощью Ctrl+V.";
            }
            catch (ExternalException)
            {
                return "Буфер обмена сейчас занят. Повторите исправление.";
            }
        }

        internal static string ConvertText(string text, int currentLayout)
        {
            if (string.IsNullOrEmpty(text) || text.Length > WindowsInput.SelectionLimit || HasCommand(text))
                return null;

            int unusedLayout;
            string converted = CorrectionEngine.ConvertSelection(text, currentLayout, out unusedLayout);
            return converted == null || HasCommand(converted) ? null : converted;
        }

        private static bool HasCommand(string text)
        {
            using (var reader = new StringReader(text))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.TrimStart().StartsWith("/", StringComparison.Ordinal))
                        return true;
                }
            }
            return false;
        }

        [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    }

    internal sealed class ClipboardShortcut : NativeWindow, IDisposable
    {
        private const int ShortcutId = 1;
        private readonly Action convert;
        public bool Registered { get; private set; }

        public ClipboardShortcut(Action convert)
        {
            this.convert = convert;
            CreateHandle(new CreateParams { Parent = new IntPtr(-3) }); // HWND_MESSAGE
            const uint altCtrlNoRepeat = 0x0001 | 0x0002 | 0x4000;
            Registered = RegisterHotKey(Handle, ShortcutId, altCtrlNoRepeat, (uint)Keys.B);
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x0312 && message.WParam == new IntPtr(ShortcutId))
                convert();
            base.WndProc(ref message);
        }

        public void Dispose()
        {
            if (Registered)
                UnregisterHotKey(Handle, ShortcutId);
            Registered = false;
            DestroyHandle();
        }

        [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr window, int id);
    }
}
