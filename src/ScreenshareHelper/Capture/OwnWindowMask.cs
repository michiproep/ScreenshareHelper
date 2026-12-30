using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace ScreenshareHelper.Capture
{
    /// <summary>
    /// Normal mode: where the tool's window is visible inside the area it mirrors, it would show itself over and over
    /// again. It can't be excluded from capture, because it is the window that is shared. So that part stays plain.
    /// </summary>
    public sealed class OwnWindowMask
    {
        private const int GridSize = 12;
        private Region visible = new Region(Rectangle.Empty); // relative to the area

        /// <summary>Looks where the window is visible inside the area now. True if that changed.</summary>
        public bool Update(Form window, Rectangle area)
        {
            var old = visible;
            visible = FindVisiblePart(window, area);
            bool changed = !visible.GetRegionData().Data.SequenceEqual(old.GetRegionData().Data);
            old.Dispose();
            return changed;
        }

        public void Draw(Graphics graphics) => graphics.FillRegion(Brushes.DimGray, visible);

        private static Region FindVisiblePart(Form window, Rectangle area)
        {
            var overlap = Rectangle.Intersect(window.Bounds, area);
            var visible = new Region(overlap);
            if (overlap.IsEmpty)
                return visible;

            // the windows above it, from the bottom to the top
            var windows = new List<(IntPtr hwnd, Rectangle bounds)>();
            var maybeTransparent = new List<int>();
            var apps = new List<Rectangle>();
            for (var hwnd = GetWindow(window.Handle, GW_HWNDPREV); hwnd != IntPtr.Zero; hwnd = GetWindow(hwnd, GW_HWNDPREV))
            {
                if (!IsShown(hwnd) || !Program.TryGetWindowBounds(hwnd, out var bounds) || !bounds.IntersectsWith(overlap))
                    continue;
                bool isApp = (GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) == 0;
                if (!CanBeTransparent(hwnd))
                    visible.Exclude(bounds);
                // desktop decoration like the boxes of Fences lets the window shine through, but claims to be opaque;
                // what belongs to an app lies on its window (e.g. the tabs of Groupy)
                else if (isApp || apps.Any(a => a.IntersectsWith(bounds)))
                    maybeTransparent.Add(windows.Count);
                if (isApp)
                    apps.Add(bounds);
                windows.Add((hwnd, Rectangle.Intersect(bounds, overlap)));
            }
            // takes longer, but usually nothing is left to check
            foreach (int index in maybeTransparent)
                ExcludeOpaqueParts(visible, windows[index].bounds, windows.Skip(index).Select(w => w.hwnd).ToList());
            visible.Translate(-area.X, -area.Y);
            return visible;
        }

        /// <summary>The window of another app that lies behind all others. Zero if there is only the desktop.</summary>
        public static IntPtr FindLastAppWindow(Form window)
        {
            var hwnd = GetWindow(window.Handle, GW_HWNDLAST);
            while (hwnd != IntPtr.Zero && (hwnd == window.Handle || !IsShown(hwnd)
                || (GetWindowLong(hwnd, GWL_EXSTYLE) & (WS_EX_TOOLWINDOW | WS_EX_TOPMOST)) != 0))
                hwnd = GetWindow(hwnd, GW_HWNDPREV);
            return hwnd;
        }

        private static bool IsShown(IntPtr hwnd) => IsWindowVisible(hwnd) && !IsIconic(hwnd)
            && !(DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0);

        /// <summary>Many tools put windows on the screen that are partly or fully transparent.</summary>
        private static bool CanBeTransparent(IntPtr hwnd) =>
            (GetWindowLong(hwnd, GWL_EXSTYLE) & (WS_EX_LAYERED | WS_EX_NOREDIRECTIONBITMAP)) != 0 || GetWindowRgnBox(hwnd, out _) != 0;

        /// <param name="windows">This window and all above it.</param>
        private static void ExcludeOpaqueParts(Region visible, Rectangle bounds, List<IntPtr> windows)
        {
            // see-through as a whole or in one color, but it can still get the mouse input
            if (GetLayeredWindowAttributes(windows[0], out _, out byte alpha, out uint flags)
                && ((flags & LWA_COLORKEY) != 0 || ((flags & LWA_ALPHA) != 0 && alpha < 255)))
                return;

            // Windows looks through the transparent parts, so ask what is there: once per cell of a grid.
            // If it is a window further up, this one can't be checked there and counts as opaque.
            for (int row = 0; row < GridSize; row++)
            {
                for (int column = 0; column < GridSize; column++)
                {
                    var cell = Rectangle.FromLTRB(
                        bounds.Left + bounds.Width * column / GridSize, bounds.Top + bounds.Height * row / GridSize,
                        bounds.Left + bounds.Width * (column + 1) / GridSize, bounds.Top + bounds.Height * (row + 1) / GridSize);
                    var center = new Point(cell.X + cell.Width / 2, cell.Y + cell.Height / 2);
                    if (visible.IsVisible(cell) && windows.Contains(GetAncestor(WindowFromPoint(center), GA_ROOT)))
                        visible.Exclude(cell);
                }
            }
        }

        #region Win32
        private const uint GW_HWNDLAST = 1;
        private const uint GW_HWNDPREV = 3;
        private const uint GA_ROOT = 2;
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOPMOST = 0x8;
        private const int WS_EX_TOOLWINDOW = 0x80;
        private const int WS_EX_LAYERED = 0x80000;
        private const int WS_EX_NOREDIRECTIONBITMAP = 0x200000;
        private const uint LWA_COLORKEY = 0x1;
        private const uint LWA_ALPHA = 0x2;
        private const int DWMWA_CLOAKED = 14;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int left, top, right, bottom;
        }

        [DllImport("user32.dll")]
        private static extern int GetWindowRgnBox(IntPtr hWnd, out RECT rect);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern bool GetLayeredWindowAttributes(IntPtr hWnd, out uint crKey, out byte bAlpha, out uint dwFlags);

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(Point point);

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hWnd, uint gaFlags);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hWnd, int dwAttribute, out int pvAttribute, int cbAttribute);
        #endregion
    }
}
