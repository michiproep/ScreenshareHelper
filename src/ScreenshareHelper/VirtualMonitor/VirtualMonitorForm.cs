using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using ScreenshareHelper.Capture;

namespace ScreenshareHelper.VirtualMonitor
{
    /// <summary>
    /// Borderless full-screen window on a virtual monitor that shows the virtual monitor capture area
    /// (scaled to fit, black bars). Share that monitor in Teams/Zoom. Independent of the main window's area.
    /// </summary>
    public sealed class VirtualMonitorForm : Form
    {
        private ParsecVirtualDisplay display;
        private Rectangle area;
        private Size? resolution;
        private Size configuredSize; // area size the monitor resolution was picked for (Auto)
        private ResilientCapture capture = new ResilientCapture();
        private AreaFrameForm areaFrame;
        private long lastBringToTop;
        private Bitmap frame;
        private readonly Timer captureTimer = new Timer();
        private Point lastCursorPos;
        private string shownError;

        public const string AutoResolution = "Auto";

        /// <summary>Choices for the resolution drop-down; Teams shares screens with up to 1080p, so that is the default.</summary>
        public static readonly string[] ResolutionChoices = { "1280x720", "1920x1080", "2560x1440", "3840x2160", AutoResolution };

        /// <summary>"1920x1080" -> 1920×1080, "Auto" (or anything else) -> null = pick the mode that fits the area.</summary>
        public static Size? ParseResolution(string text)
        {
            var parts = (text ?? "").Split('x');
            return parts.Length == 2 && int.TryParse(parts[0], out int w) && int.TryParse(parts[1], out int h) && w > 0 && h > 0
                ? new Size(w, h)
                : null;
        }

        /// <summary>Asks whether to install the missing driver now.</summary>
        public static bool AskToInstallDriver()
        {
            var text = "The virtual monitor needs the free Parsec Virtual Display Driver (signed by Parsec, installed once with administrator rights).\n\n" +
                "Download and install it now?";
            return MessageBox.Show(text, "ScreenshareHelper", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes;
        }

        public static bool AskToRepairDriver()
        {
            var restart = new TaskDialogButton("Restart driver") { ShowShieldIcon = true };
            var page = new TaskDialogPage
            {
                Caption = "ScreenshareHelper",
                Heading = "The virtual monitor driver is not working",
                Text = "The Parsec Virtual Display Driver is installed, but not working (e.g. after a driver crash). Restarting it usually helps and needs administrator rights.",
                Icon = TaskDialogIcon.Warning,
                AllowCancel = true,
                Buttons = { restart, new TaskDialogButton("Not now") },
            };
            return TaskDialog.ShowDialog(page) == restart;
        }

        /// <param name="display">A display created by <see cref="CreateDisplay"/>; null creates it here (blocks the caller).</param>
        public VirtualMonitorForm(Rectangle area, Size? resolution, ParsecVirtualDisplay display = null)
        {
            this.area = area;
            configuredSize = area.Size;
            this.resolution = resolution;
            Text = "ScreenshareHelper virtual monitor";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = Color.Black;
            DoubleBuffered = true;

            this.display = display ?? CreateDisplay(area, resolution);
            Bounds = this.display.Bounds;
            if (Properties.Settings.Default.ShowAreaFrame)
                areaFrame = new AreaFrameForm(area);

            captureTimer.Interval = 1000 / Program.Fps;
            captureTimer.Tick += CaptureTimer_Tick;
            captureTimer.Start();
        }

        /// <summary>Plugs in and configures a virtual monitor. Can block for many seconds if the driver is stuck: not for the UI thread.</summary>
        public static ParsecVirtualDisplay CreateDisplay(Rectangle area, Size? resolution)
        {
            var display = new ParsecVirtualDisplay();
            try
            {
                display.Configure(area.Size, resolution);
                return display;
            }
            catch
            {
                display.Dispose();
                throw;
            }
        }

        /// <summary>False if the virtual monitor was lost (see <see cref="ParsecVirtualDisplay.IsAlive"/>).</summary>
        public bool IsAlive => display != null && display.IsAlive;

        /// <summary>Shows another area and/or switches the resolution (with Auto also when the area size changed).</summary>
        /// <param name="keepAutoResolution">Don't adapt an Auto resolution to the area size: it changes all the time while following a window.</param>
        public void SetArea(Rectangle newArea, Size? newResolution, bool keepAutoResolution = false)
        {
            bool reconfigure = newResolution != resolution || (!newResolution.HasValue && !keepAutoResolution && newArea.Size != configuredSize);
            area = newArea;
            resolution = newResolution;
            areaFrame?.SetArea(area);
            if (reconfigure && display != null)
            {
                display.Configure(area.Size, resolution);
                configuredSize = area.Size;
                Bounds = display.Bounds;
            }
            Invalidate();
        }

        /// <summary>Keeps the last picture as long as this returns true for the area.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal Func<Rectangle, bool> MustFreeze { get; set; }

        /// <summary>The red frame around the shared area on your screen.</summary>
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool ShowAreaFrame
        {
            get => areaFrame != null;
            set
            {
                if (value == ShowAreaFrame)
                    return;
                if (value)
                {
                    areaFrame = new AreaFrameForm(area);
                    if (Visible)
                        areaFrame.Show();
                }
                else
                {
                    areaFrame.Close();
                    areaFrame.Dispose();
                    areaFrame = null;
                }
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            areaFrame?.Show();
        }

        // don't take the focus from the main window or the presenter's app
        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80; // WS_EX_TOOLWINDOW: not in Alt+Tab
                return cp;
            }
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            // WinForms suggests a DPI-scaled size, but the window must cover the monitor exactly
            if (display != null)
                Bounds = display.Bounds;
        }

        private void CaptureTimer_Tick(object sender, EventArgs e)
        {
            if (capture == null || area.Width <= 0 || area.Height <= 0)
                return;

            // Windows can move the monitor (resolution or layout change): keep covering it
            var bounds = display.Bounds;
            if (!bounds.IsEmpty && bounds != Bounds)
                Bounds = bounds;

            // other topmost windows (e.g. the Teams sharing bar) may have covered the frame
            if (Environment.TickCount64 - lastBringToTop > 1000)
            {
                lastBringToTop = Environment.TickCount64;
                areaFrame?.BringToTop();
            }

            if (MustFreeze?.Invoke(area) == true)
                return;

            if (frame == null || frame.Size != area.Size)
            {
                frame?.Dispose();
                frame = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppRgb);
            }

            bool changed = capture.Capture(area, frame);
            var error = capture.Error;
            bool errorChanged = error != shownError;
            shownError = error;

            var cursorPos = Cursor.Position;
            bool cursorMoved = Program.CopyMouse && cursorPos != lastCursorPos;
            lastCursorPos = cursorPos;
            if (changed || cursorMoved || errorChanged)
                Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (frame == null)
                return;
            try
            {
                var g = e.Graphics;
                var dest = FitRectangle(frame.Size, ClientSize);
                g.CompositingMode = CompositingMode.SourceCopy;
                g.InterpolationMode = dest.Size == frame.Size ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBilinear;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(frame, dest, new Rectangle(Point.Empty, frame.Size), GraphicsUnit.Pixel);
                g.CompositingMode = CompositingMode.SourceOver;

                if (Program.CopyMouse)
                    DrawMousePointer(g, dest);
                if (shownError != null)
                {
                    using var font = new Font(FontFamily.GenericMonospace, 10f);
                    g.DrawString(shownError, font, Brushes.Yellow, 3, 2);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
            }
        }

        private static Rectangle FitRectangle(Size content, Size target)
        {
            double scale = Math.Min((double)target.Width / content.Width, (double)target.Height / content.Height);
            int w = (int)Math.Round(content.Width * scale), h = (int)Math.Round(content.Height * scale);
            return new Rectangle((target.Width - w) / 2, (target.Height - h) / 2, w, h);
        }

        private void DrawMousePointer(Graphics g, Rectangle dest)
        {
            var info = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
            if (!GetCursorInfo(ref info) || info.flags != CURSOR_SHOWING || !area.Contains(info.ptScreenPos.x, info.ptScreenPos.y))
                return;

            int hotX = 0, hotY = 0;
            if (GetIconInfo(info.hCursor, out var icon))
            {
                hotX = icon.xHotspot;
                hotY = icon.yHotspot;
                if (icon.hbmMask != IntPtr.Zero) DeleteObject(icon.hbmMask);
                if (icon.hbmColor != IntPtr.Zero) DeleteObject(icon.hbmColor);
            }

            // pointer position scaled like the image, the pointer itself keeps its normal size
            double scale = (double)dest.Width / area.Width;
            int x = dest.X + (int)Math.Round((info.ptScreenPos.x - area.X) * scale) - hotX;
            int y = dest.Y + (int)Math.Round((info.ptScreenPos.y - area.Y) * scale) - hotY;
            var hdc = g.GetHdc();
            try
            {
                DrawIcon(hdc, x, y, info.hCursor);
            }
            finally
            {
                g.ReleaseHdc(hdc);
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            captureTimer.Stop();
            areaFrame?.Close();
            areaFrame = null;
            base.OnFormClosing(e);
        }

        /// <summary>
        /// Removes the monitor and releases the capture. Not done while closing (see Form1.ReleaseCaptureResources).
        /// </summary>
        public void ReleaseResources() => ReleaseResourcesAsync().GetAwaiter().GetResult();

        /// <summary>Like <see cref="ReleaseResources"/>, but removing the monitor from the driver does not block the calling (UI) thread.</summary>
        public Task ReleaseResourcesAsync()
        {
            captureTimer.Stop();
            try
            {
                capture?.Dispose();
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
            }
            capture = null;
            areaFrame?.Dispose();
            areaFrame = null;
            var removed = display;
            display = null;
            frame?.Dispose();
            frame = null;
            return removed == null ? Task.CompletedTask : Task.Run(removed.Dispose);
        }

        #region Win32
        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct CURSORINFO
        {
            public int cbSize;
            public int flags;
            public IntPtr hCursor;
            public POINT ptScreenPos;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ICONINFO
        {
            public bool fIcon;
            public int xHotspot;
            public int yHotspot;
            public IntPtr hbmMask;
            public IntPtr hbmColor;
        }

        private const int CURSOR_SHOWING = 0x1;

        [DllImport("user32.dll")]
        private static extern bool GetCursorInfo(ref CURSORINFO pci);

        [DllImport("user32.dll")]
        private static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO iconInfo);

        [DllImport("user32.dll")]
        private static extern bool DrawIcon(IntPtr hDC, int x, int y, IntPtr hIcon);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);
        #endregion
    }
}
