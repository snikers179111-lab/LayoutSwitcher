using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

namespace LayoutSwitcher
{
    internal sealed class MinecraftChatFrame : IDisposable
    {
        public const int Rows = 128;
        public const int Lanes = 5;
        private const int LaneWidth = 8;
        private readonly Bitmap strip = new Bitmap(LaneWidth, Rows, PixelFormat.Format32bppRgb);
        private readonly Graphics surface;
        private readonly byte[] pixels = new byte[LaneWidth * Rows * 4];

        public MinecraftChatFrame()
        {
            surface = Graphics.FromImage(strip);
        }

        public static IntPtr ActiveGame()
        {
            IntPtr window = GetForegroundWindow();
            var value = new StringBuilder(128);
            GetClassName(window, value, value.Capacity);
            if (!value.ToString().StartsWith("GLFW", StringComparison.Ordinal))
                return IntPtr.Zero;

            value.Clear();
            GetWindowText(window, value, value.Capacity);
            string title = value.ToString();
            return title.StartsWith("Minecraft ", StringComparison.Ordinal) || title.StartsWith("Minecraft* ", StringComparison.Ordinal)
                ? window : IntPtr.Zero;
        }

        public static bool? IsCursorVisible()
        {
            var cursor = new CursorInfo { Size = Marshal.SizeOf(typeof(CursorInfo)) };
            return GetCursorInfo(ref cursor) ? (cursor.Flags & 1) != 0 : (bool?)null;
        }

        public bool Read(IntPtr window, int[,] rows, out Rectangle bounds)
        {
            bounds = Rectangle.Empty;
            if (GetForegroundWindow() != window)
                return false;

            IntPtr priorDpi = SetThreadDpiAwarenessContext(new IntPtr(-4));
            try
            {
                Rect client;
                var start = new Point();
                if (!GetClientRect(window, out client) || !ClientToScreen(window, ref start) || client.Right < 320 || client.Bottom < 240)
                    return false;

                bounds = new Rectangle(start.X, start.Y, client.Right, client.Bottom);
                int top = bounds.Bottom - Rows;
                for (int lane = 0; lane < Lanes; lane++)
                {
                    int left = bounds.Left + bounds.Width * (44 + 12 * lane) / 100;
                    if (!BelongsToGame(window, left, top) || !BelongsToGame(window, left + LaneWidth - 1, bounds.Bottom - 1))
                        return false;

                    surface.CopyFromScreen(left, top, 0, 0, strip.Size, CopyPixelOperation.SourceCopy);
                    ReadRows(rows, lane);
                }
                return GetForegroundWindow() == window;
            }
            catch (Exception)
            {
                // A minimized, covered, or exclusive full-screen window may not be readable.
                return false;
            }
            finally
            {
                if (priorDpi != IntPtr.Zero)
                    SetThreadDpiAwarenessContext(priorDpi);
            }
        }

        private void ReadRows(int[,] rows, int lane)
        {
            var data = strip.LockBits(new Rectangle(Point.Empty, strip.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try
            {
                Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
                for (int row = 0; row < Rows; row++)
                {
                    int total = 0;
                    for (int column = 0; column < LaneWidth; column++)
                    {
                        int offset = (row * LaneWidth + column) * 4;
                        total += (pixels[offset] + 2 * pixels[offset + 1] + pixels[offset + 2]) / 4;
                    }
                    rows[lane, Rows - row - 1] = total / LaneWidth;
                }
            }
            finally
            {
                strip.UnlockBits(data);
            }
        }

        private static bool BelongsToGame(IntPtr window, int x, int y)
        {
            IntPtr child = WindowFromPoint(new Point(x, y));
            return child == window || IsChild(window, child);
        }

        public static void PlaceIndicator(IntPtr window, Point position, Size size)
        {
            IntPtr priorDpi = SetThreadDpiAwarenessContext(new IntPtr(-4));
            try
            {
                const uint showWithoutActivation = 0x0010 | 0x0040;
                SetWindowPos(window, new IntPtr(-1), position.X, position.Y, size.Width, size.Height, showWithoutActivation);
            }
            finally
            {
                if (priorDpi != IntPtr.Zero)
                    SetThreadDpiAwarenessContext(priorDpi);
            }
        }

        public void Dispose()
        {
            surface.Dispose();
            strip.Dispose();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct CursorInfo
        {
            public int Size, Flags;
            public IntPtr Cursor;
            public Point Position;
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder value, int capacity);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr window, StringBuilder value, int capacity);
        [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CursorInfo cursor);
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out Rect bounds);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window, ref Point point);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point point);
        [DllImport("user32.dll")] private static extern bool IsChild(IntPtr parent, IntPtr window);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    }
}
