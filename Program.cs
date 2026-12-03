using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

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
                    using (var minecraft = new MinecraftChatDetector())
                    using (var switcher = new KeyboardSwitcher(new CorrectionEngine(), exclusions, minecraft))
                    using (var tray = new Tray(switcher, exclusions, minecraft))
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
        private readonly NotifyIcon icon;
        private readonly ContextMenuStrip menu;
        private readonly Icon trayImage;
        private readonly ClipboardShortcut clipboardShortcut;

        public Tray(KeyboardSwitcher switcher, AppExclusions exclusions, MinecraftChatDetector minecraft)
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
            var clipboard = new ToolStripMenuItem("Исправить скопированный текст");
            clipboard.Click += delegate { ConvertClipboard(); };
            menu.Items.Add(clipboard);
            var minecraftIndicator = new ToolStripMenuItem("Автоисправление в чате Minecraft") { CheckOnClick = true };
            minecraftIndicator.CheckedChanged += delegate { minecraft.Enabled = minecraftIndicator.Checked; };
            menu.Items.Add(minecraftIndicator);
            menu.Items.Add("Исключения для приложений…", null, delegate
            {
                bool wasEnabled = switcher.Enabled;
                switcher.Enabled = false;
                try { EditExclusions(exclusions); }
                finally { switcher.Enabled = wasEnabled; }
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
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Выход", null, delegate { ExitThread(); });

            icon = new NotifyIcon
            {
                Icon = trayImage,
                ContextMenuStrip = menu,
                Text = "Переключатель RU / EN",
                Visible = true
            };
            clipboardShortcut = new ClipboardShortcut(ConvertClipboard);
            if (clipboardShortcut.Registered)
                clipboard.ShortcutKeyDisplayString = "Ctrl+Alt+B";

            bool layoutsReady = WindowsInput.FindLayout(WindowsInput.EnglishLayout) != IntPtr.Zero &&
                WindowsInput.FindLayout(WindowsInput.RussianLayout) != IntPtr.Zero;
            icon.ShowBalloonTip(3500, "Переключатель RU / EN",
                layoutsReady ? "Автоисправление включено. Попробуйте ghbdtn и пробел в английской раскладке."
                    : "Добавьте в параметрах Windows раскладки Русская и Английская (США).", ToolTipIcon.Info);
        }

        private void ConvertClipboard()
        {
            string status = ClipboardConversion.ChangeLayout();
            icon.ShowBalloonTip(2200, "Переключатель RU / EN", status, ToolTipIcon.Info);
        }

        private static void EditExclusions(AppExclusions exclusions)
        {
            using (var window = new Form())
            {
                window.Text = "Исключения для приложений";
                window.StartPosition = FormStartPosition.CenterScreen;
                window.ClientSize = new Size(480, 265);
                window.MinimumSize = new Size(380, 240);
                window.MinimizeBox = false;

                var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 3 };
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

                var label = new Label { AutoSize = true, Text = "Введите по одному имени программы на строку.\nНапример, notepad.exe или Code.exe." };
                var names = new TextBox { Multiline = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Lines = exclusions.List() };
                var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, AutoSize = true };
                var cancel = new Button { Text = "Отмена", DialogResult = DialogResult.Cancel, AutoSize = true };
                var save = new Button { Text = "Сохранить", AutoSize = true };
                save.Click += delegate
                {
                    try
                    {
                        exclusions.Save(names.Lines);
                        window.DialogResult = DialogResult.OK;
                    }
                    catch (Exception error)
                    {
                        MessageBox.Show(window, error.Message, "Список исключений", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                };

                buttons.Controls.Add(cancel);
                buttons.Controls.Add(save);
                layout.Controls.Add(label, 0, 0);
                layout.Controls.Add(names, 0, 1);
                layout.Controls.Add(buttons, 0, 2);
                window.Controls.Add(layout);
                window.CancelButton = cancel;
                window.ActiveControl = names;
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
