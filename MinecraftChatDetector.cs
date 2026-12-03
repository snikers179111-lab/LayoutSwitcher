using System;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace LayoutSwitcher
{
    internal sealed class MinecraftChatDetector : IDisposable
    {
        private readonly MinecraftChatFrame frame = new MinecraftChatFrame();
        private readonly Timer timer = new Timer { Interval = 65 };
        private readonly ChatIndicator indicator = new ChatIndicator();
        private int[,] before = new int[MinecraftChatFrame.Lanes, MinecraftChatFrame.Rows];
        private int[,] after = new int[MinecraftChatFrame.Lanes, MinecraftChatFrame.Rows];
        private IntPtr window;
        private Rectangle baselineBounds;
        private int baselineTick, openedTick, matches, misses;
        private bool hasBaseline;
        private object draft;
        private bool skipDraftWord;
        private int draftKeys;
        private Phase phase;

        private enum Phase { Waiting, Opening, Chat, OpeningCommand }

        public event Action<IntPtr> CommandOpened;

        public MinecraftChatDetector()
        {
            timer.Tick += Tick;
        }

        public bool Enabled
        {
            get { return timer.Enabled; }
            set
            {
                timer.Enabled = value;
                if (!value)
                    Reset();
            }
        }

        public bool ObserveKey(WindowsInput.KeyboardEvent input)
        {
            if (!Enabled)
                return false;

            uint key = input.Key;
            bool chatKey = key == 0x54 || input.Scan == 0x14;
            bool slashKey = input.Scan == 0x35 || input.Scan == 0x2B || key == 0x6F || key == 0xBF;
            if (chatKey || slashKey)
                TrackActiveGame();
            if (window == IntPtr.Zero)
                return false;

            bool modifier = WindowsInput.IsModifier(key);
            bool shortcut = !modifier && (Down(0x11) || Down(0x12) || (input.Flags & 0x20) != 0 || Down(0x5B) || Down(0x5C));
            if (key == 0x1B || key == 0x0D || key == 0x09 || (key >= 0x21 && key <= 0x2E) ||
                (key >= 0x70 && key <= 0x87) || key == 0xE7 || shortcut)
            {
                Reset();
                return false;
            }

            if (slashKey)
            {
                if (phase == Phase.OpeningCommand)
                    return true;

                bool commandKey = input.Scan == 0x35 && (input.Flags & 1) == 0 && !Down(0x10);
                bool openFromWorld = phase == Phase.Waiting && commandKey && MinecraftChatFrame.IsCursorVisible() == false;
                bool? typedSlash = draft != null ? TypesSlash(input) : null;
                bool firstSlashInChat = typedSlash == true && draftKeys == 0 && MinecraftChatFrame.IsCursorVisible() == true &&
                    (phase == Phase.Chat || ChatBandVisible());
                if (openFromWorld || firstSlashInChat)
                {
                    openedTick = Environment.TickCount;
                    phase = Phase.OpeningCommand;
                    HideDraft();
                    return true;
                }

                if (typedSlash != false)
                {
                    Reset();
                    return false;
                }
            }

            if (phase != Phase.Waiting)
            {
                // Keep the draft well below Minecraft's input limit, including key repeats.
                if (!modifier && key != 0x14 && ++draftKeys > 200)
                    InvalidateDraft();
                return false;
            }

            if (!chatKey || MinecraftChatFrame.IsCursorVisible() != false ||
                (!HasRecentBaseline() && !CaptureBaseline()))
                return false;

            openedTick = Environment.TickCount;
            draft = new object();
            phase = Phase.Opening;
            return true;
        }

        public object ReadDraft(WindowsInput.Focus focus, uint key)
        {
            if (draft == null || focus.Window != window || focus.Target != window)
                return null;

            bool cursorVisible = MinecraftChatFrame.IsCursorVisible() == true;

            if (phase == Phase.Opening && !skipDraftWord && cursorVisible && ChatBandVisible())
                ShowIndicator();

            if (phase == Phase.Chat && cursorVisible && !skipDraftWord)
                return draft;

            // A word started before the chat was visible could already contain untracked characters.
            skipDraftWord = key != 0x20 || Down(0x10);
            return null;
        }

        public bool ConfirmDraft(WindowsInput.Focus focus, object instance)
        {
            if (phase != Phase.Chat || instance == null || instance != draft || focus.Target != window || focus.Window != window ||
                MinecraftChatFrame.IsCursorVisible() != true || !ChatBandVisible())
            {
                Reset();
                return false;
            }
            return true;
        }

        public void InvalidateDraft()
        {
            Reset();
        }

        private void HideDraft()
        {
            draft = null;
            if (indicator.Visible)
                indicator.Hide();
        }

        private bool ChatBandVisible()
        {
            Rectangle bounds;
            return frame.Read(window, after, out bounds) && bounds == baselineBounds && MinecraftChatBand.Matches(before, after);
        }

        private bool HasRecentBaseline()
        {
            return hasBaseline && unchecked(Environment.TickCount - baselineTick) <= 250;
        }

        private bool CaptureBaseline()
        {
            Rectangle bounds;
            if (!frame.Read(window, after, out bounds))
                return false;

            // A failed capture may update some lanes. Keep the last complete frame until another succeeds.
            var previous = before;
            before = after;
            after = previous;
            baselineBounds = bounds;
            baselineTick = Environment.TickCount;
            hasBaseline = true;
            return true;
        }

        private bool? TypesSlash(WindowsInput.KeyboardEvent input)
        {
            WindowsInput.Focus focus = WindowsInput.ReadFocus();
            if (!focus.IsValid || focus.Window != window || focus.Target != window)
                return null;

            var state = new byte[256];
            state[0x10] = Down(0x10) ? (byte)0x80 : (byte)0;
            var text = new StringBuilder(8);
            return WindowsInput.ToUnicodeEx(input.Key, input.Scan, state, text, text.Capacity, 4,
                WindowsInput.GetKeyboardLayout(focus.Thread)) == 1 && text[0] == '/';
        }

        private void TrackActiveGame()
        {
            IntPtr active = MinecraftChatFrame.ActiveGame();
            if (active != window)
            {
                Reset();
                window = active;
            }
        }

        private void Tick(object sender, EventArgs args)
        {
            TrackActiveGame();
            if (window == IntPtr.Zero)
                return;

            bool? cursor = MinecraftChatFrame.IsCursorVisible();
            if (phase == Phase.Waiting)
            {
                if (cursor == false)
                    CaptureBaseline();
                else
                    hasBaseline = false;
                return;
            }

            int sinceOpen = unchecked(Environment.TickCount - openedTick);
            if (phase == Phase.OpeningCommand)
            {
                // Command suggestions can change the pixels around the input bar.
                // The command shortcut starts with the game's cursor hidden, or in a confirmed chat.
                if (sinceOpen > 850)
                    Reset();
                else if (cursor == true && sinceOpen >= 30)
                {
                    Reset();
                    if (CommandOpened != null)
                        CommandOpened(window);
                }
                return;
            }

            if (phase == Phase.Opening && sinceOpen > 850)
            {
                Reset();
                return;
            }

            if (phase == Phase.Chat && cursor != true)
            {
                Reset();
                return;
            }
            if (cursor != true)
                return;

            Rectangle bounds;
            bool captured = frame.Read(window, after, out bounds);
            if (captured && bounds != baselineBounds)
            {
                Reset();
                return;
            }

            if (!captured || !MinecraftChatBand.Matches(before, after))
            {
                matches = 0;
                if (phase == Phase.Chat && ++misses >= 5)
                    Reset();
                return;
            }

            misses = 0;
            if (phase == Phase.Opening && ++matches >= 2)
                ShowIndicator();
        }

        private void ShowIndicator()
        {
            phase = Phase.Chat;
            if (draft != null)
                indicator.Place(baselineBounds);
        }

        private static bool Down(int key)
        {
            return WindowsInput.GetAsyncKeyState(key) < 0;
        }

        private void Reset()
        {
            phase = Phase.Waiting;
            hasBaseline = false;
            skipDraftWord = false;
            matches = misses = draftKeys = 0;
            HideDraft();
        }

        public void Dispose()
        {
            timer.Dispose();
            indicator.Dispose();
            frame.Dispose();
        }

        private sealed class ChatIndicator : Form
        {
            public ChatIndicator()
            {
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                TopMost = true;
                Opacity = 0.94;
                ClientSize = new Size(190, 42);
                BackColor = Color.FromArgb(19, 38, 53);
                var label = new Label
                {
                    Dock = DockStyle.Fill,
                    Text = "Чат обнаружен",
                    TextAlign = ContentAlignment.MiddleCenter,
                    ForeColor = Color.FromArgb(182, 249, 229)
                };
                Controls.Add(label);
            }

            protected override bool ShowWithoutActivation { get { return true; } }

            protected override CreateParams CreateParams
            {
                get
                {
                    var parameters = base.CreateParams;
                    parameters.ExStyle |= 0x08000000 | 0x00000080 | 0x00000020; // non-activating tool window, click-through with opacity
                    return parameters;
                }
            }

            public void Place(Rectangle game)
            {
                var location = new Point(game.Left + (game.Width - Width) / 2, game.Top + 20);
                Location = location;
                if (!Visible)
                    Show();
                MinecraftChatFrame.PlaceIndicator(Handle, location, Size);
                Refresh();
            }
        }
    }

    internal static class MinecraftChatBand
    {
        public static bool Matches(int[,] before, int[,] after)
        {
            // The input bar fills the bottom of the viewport, with a small margin below it.
            // Check the expected bounds at each GUI scale and allow for rounding in the renderer.
            for (int scale = 1; scale <= 8; scale++)
            {
                for (int offset = 0; offset < scale; offset++)
                {
                    int lower = 2 * scale + offset;
                    int upper = 14 * scale + offset;
                    int width = Math.Max(2, scale);
                    int matched = 0;
                    for (int lane = 0; lane < MinecraftChatFrame.Lanes; lane++)
                    {
                        int band = Darkening(before, after, lane, lower + width, upper - width);
                        int below = Darkening(before, after, lane, lower - width, lower);
                        int above = Darkening(before, after, lane, upper, upper + width);
                        int edge = Math.Max(0, Math.Max(below, above));
                        bool clearBand = band >= 8 && band - edge >= 7;
                        // Dark terrain has less brightness to lose, but the drop still follows both edges.
                        bool dimBand = band >= 3 && band - edge >= 3 &&
                            band * 4 >= Mean(before, lane, lower + width, upper - width);
                        if ((clearBand || dimBand) && ++matched >= 2)
                            return true;
                    }
                }
            }
            return false;
        }

        private static int Darkening(int[,] before, int[,] after, int lane, int start, int end)
        {
            int total = 0;
            for (int row = start; row < end; row++)
                total += before[lane, row] - after[lane, row];
            return total / (end - start);
        }

        private static int Mean(int[,] rows, int lane, int start, int end)
        {
            int total = 0;
            for (int row = start; row < end; row++)
                total += rows[lane, row];
            return total / (end - start);
        }
    }
}
