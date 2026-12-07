using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LayoutSwitcher
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool firstInstance;
            using (var running = new Mutex(true, @"Local\RuEnLayoutSwitcher", out firstInstance))
            {
                if (!firstInstance)
                {
                    MessageBox.Show("Переключатель уже работает в области уведомлений.", "Переключатель RU / EN");
                    return;
                }

                try
                {
                    string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LayoutSwitcher");
                    var exclusions = new AppExclusions(Path.Combine(folder, "excluded-apps.txt"));
                    var dictionary = new PersonalDictionary(Path.Combine(folder, "personal-dictionary.txt"));
                    using (var minecraft = new MinecraftChatDetector())
                    using (var switcher = new KeyboardSwitcher(new CorrectionEngine(dictionary), exclusions, minecraft))
                    using (var tray = new Tray(switcher, exclusions, minecraft, dictionary))
                        Application.Run(tray);
                }
                catch (Exception error)
                {
                    MessageBox.Show(error.Message, "Не удалось запустить переключатель", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }
    }

    internal sealed class Tray : ApplicationContext
    {
        private const string StartupKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string StartupValue = "LayoutSwitcher";
        private readonly NotifyIcon icon;
        private readonly ContextMenuStrip menu;
        private readonly Icon trayImage;
        private readonly ClipboardShortcut clipboardShortcut;

        public Tray(KeyboardSwitcher switcher, AppExclusions exclusions, MinecraftChatDetector minecraft, PersonalDictionary dictionary)
        {
            using (var stream = typeof(Tray).Assembly.GetManifestResourceStream("LayoutSwitcher.ico"))
                trayImage = new Icon(stream, SystemInformation.SmallIconSize);

            menu = new ContextMenuStrip();
            var enabled = new ToolStripMenuItem("Автоисправление включено") { Checked = true };
            enabled.Click += delegate
            {
                switcher.Enabled = !switcher.Enabled;
                enabled.Checked = switcher.Enabled;
                enabled.Text = switcher.Enabled ? "Автоисправление включено" : "Автоисправление на паузе";
                icon.Text = switcher.Enabled ? "Переключатель RU / EN" : "Переключатель RU / EN — пауза";
            };
            menu.Items.Add(enabled);
            var minecraftIndicator = new ToolStripMenuItem("Автоисправление в чате Minecraft") { CheckOnClick = true };
            minecraftIndicator.CheckedChanged += delegate { minecraft.Enabled = minecraftIndicator.Checked; };
            menu.Items.Add(minecraftIndicator);
            menu.Items.Add("Личный словарь…", null, delegate
            {
                EditList(switcher, "Личный словарь", "Введите правильное написание, по одному слову на строку.\nЕсли нужны разные формы, добавьте каждую отдельно.",
                    dictionary.List(), dictionary.Save);
            });
            menu.Items.Add("Как пользоваться", null, delegate
            {
                MessageBox.Show("Напечатайте ghbdtn в английской раскладке или руддщ в русской и нажмите пробел или Enter.\n\n" +
                    "Ctrl+Alt+R — исправить выделенный текст.\n" +
                    "Ctrl+Alt+Z — отменить последнюю автозамену сразу после неё.\n" +
                    "Ctrl+Alt+B — исправить скопированный текст в буфере обмена.\n\n" +
                    "Используются Русская и Английская (США) раскладки.",
                    "Переключатель RU / EN", MessageBoxButtons.OK, MessageBoxIcon.Information);
            });
            menu.Items.Add("Настройки…", null, delegate { ShowSettings(switcher, exclusions); });

            icon = new NotifyIcon
            {
                Icon = trayImage,
                ContextMenuStrip = menu,
                Text = "Переключатель RU / EN",
                Visible = true
            };
            clipboardShortcut = new ClipboardShortcut(ConvertClipboard);

            bool layoutsReady = WindowsInput.FindLayout(WindowsInput.EnglishLayout) != IntPtr.Zero &&
                WindowsInput.FindLayout(WindowsInput.RussianLayout) != IntPtr.Zero;
            icon.ShowBalloonTip(3500, "Переключатель RU / EN",
                layoutsReady ? "Автоисправление включено. Попробуйте ghbdtn и пробел в английской раскладке."
                    : "Добавьте в параметрах Windows раскладки Русская и Английская (США).", ToolTipIcon.Info);
        }

        private bool settingsOpen;

        private void ShowSettings(KeyboardSwitcher switcher, AppExclusions exclusions)
        {
            if (settingsOpen)
                return;

            settingsOpen = true;
            try
            {
                using (var window = new Form
                {
                    Text = "Настройки LayoutSwitcher",
                    StartPosition = FormStartPosition.CenterScreen,
                    FormBorderStyle = FormBorderStyle.FixedDialog,
                    ClientSize = new Size(360, 232),
                    MaximizeBox = false,
                    MinimizeBox = false,
                    Icon = trayImage
                })
                {
                    var layout = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
                        WrapContents = false, Padding = new Padding(12), AutoScroll = true };
                    var startup = new CheckBox { Text = "Запускать вместе с Windows", AutoSize = true, AutoCheck = false };
                    string command = "\"" + Application.ExecutablePath + "\"";
                    try
                    {
                        using (var key = Registry.CurrentUser.OpenSubKey(StartupKey))
                            startup.Checked = key != null && string.Equals(key.GetValue(StartupValue) as string,
                                command, StringComparison.OrdinalIgnoreCase);
                    }
                    catch (Exception)
                    {
                        startup.Enabled = false;
                    }
                    startup.Click += delegate
                    {
                        try
                        {
                            bool enable = !startup.Checked;
                            if (enable && command.Length > 260)
                                throw new InvalidOperationException("Переместите EXE в папку с более коротким путём и повторите попытку.");
                            using (var key = Registry.CurrentUser.CreateSubKey(StartupKey))
                            {
                                if (enable)
                                    key.SetValue(StartupValue, command, RegistryValueKind.String);
                                else
                                    key.DeleteValue(StartupValue, false);
                            }
                            startup.Checked = enable;
                        }
                        catch (Exception error)
                        {
                            MessageBox.Show(window, error.Message, "Автозапуск LayoutSwitcher", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        }
                    };
                    layout.Controls.Add(startup);
                    AddSettingsButton(layout, clipboardShortcut.Registered
                        ? "Исправить скопированный текст (Ctrl+Alt+B)" : "Исправить скопированный текст", ConvertClipboard);
                    AddSettingsButton(layout, "Исключения для приложений…", delegate
                    {
                        EditList(switcher, "Исключения для приложений", "Введите по одному имени программы на строку.\nНапример, notepad.exe или Code.exe.",
                            exclusions.List(), exclusions.Save);
                    });
                    AddSettingsButton(layout, "Источники словарей…", delegate
                    {
                        using (var reader = new StreamReader(typeof(Tray).Assembly.GetManifestResourceStream("Dictionary-notice.txt")))
                            MessageBox.Show(window, reader.ReadToEnd(), "Источники словарей", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    });
                    AddSettingsButton(layout, "Закрыть настройки", delegate { window.DialogResult = DialogResult.Cancel; });
                    AddSettingsButton(layout, "Выйти из LayoutSwitcher", delegate { window.DialogResult = DialogResult.Yes; });
                    window.Controls.Add(layout);
                    if (window.ShowDialog() == DialogResult.Yes)
                        ExitThread();
                }
            }
            finally { settingsOpen = false; }
        }

        private static void AddSettingsButton(FlowLayoutPanel layout, string text, Action action)
        {
            var button = new Button { Text = text, AutoSize = true, MinimumSize = new Size(308, 28) };
            button.Click += delegate { action(); };
            layout.Controls.Add(button);
        }

        private void ConvertClipboard()
        {
            string status = ClipboardConversion.ChangeLayout();
            icon.ShowBalloonTip(2200, "Переключатель RU / EN", status, ToolTipIcon.Info);
        }

        private static void EditList(KeyboardSwitcher switcher, string title, string instructions, string[] lines, Action<string[]> saveList)
        {
            bool wasEnabled = switcher.Enabled;
            switcher.Enabled = false;
            try { ShowListEditor(title, instructions, lines, saveList); }
            finally { switcher.Enabled = wasEnabled; }
        }

        private static void ShowListEditor(string title, string instructions, string[] lines, Action<string[]> saveList)
        {
            using (var window = new Form())
            {
                window.Text = title;
                window.StartPosition = FormStartPosition.CenterScreen;
                window.ClientSize = new Size(480, 265);
                window.MinimumSize = new Size(380, 240);
                window.MinimizeBox = false;

                var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 3 };
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

                var label = new Label { AutoSize = true, Text = instructions };
                var entries = new TextBox { Multiline = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Lines = lines };
                var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, AutoSize = true };
                var cancel = new Button { Text = "Отмена", DialogResult = DialogResult.Cancel, AutoSize = true };
                var save = new Button { Text = "Сохранить", AutoSize = true };
                save.Click += delegate
                {
                    try
                    {
                        saveList(entries.Lines);
                        window.DialogResult = DialogResult.OK;
                    }
                    catch (Exception error)
                    {
                        MessageBox.Show(window, error.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                };

                buttons.Controls.Add(cancel);
                buttons.Controls.Add(save);
                layout.Controls.Add(label, 0, 0);
                layout.Controls.Add(entries, 0, 1);
                layout.Controls.Add(buttons, 0, 2);
                window.Controls.Add(layout);
                window.CancelButton = cancel;
                window.ActiveControl = entries;
                window.ShowDialog();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                clipboardShortcut.Dispose();
                icon.Visible = false;
                icon.Dispose();
                trayImage.Dispose();
                menu.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
