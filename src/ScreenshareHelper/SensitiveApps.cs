using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using ScreenshareHelper.Properties;

namespace ScreenshareHelper
{
    /// <summary>
    /// Apps with confidential content, added by the user (process names). Following the active window never shares them
    /// (<see cref="Settings.FollowIgnoredApps"/>) or asks first (<see cref="Settings.FollowAskApps"/>).
    /// </summary>
    internal static class SensitiveApps
    {
        public static List<string> Names => Split(Settings.Default.FollowIgnoredApps)
            .Concat(Split(Settings.Default.FollowAskApps))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();

        /// <summary>Never shared while following; the user is asked first about the others.</summary>
        public static bool IsNeverShared(string name) => Contains(Split(Settings.Default.FollowIgnoredApps), name);

        /// <summary>Adds an app or changes how it is treated.</summary>
        public static void Set(string name, bool neverShare)
        {
            Remove(name);
            if (neverShare)
                Settings.Default.FollowIgnoredApps = string.Join(";", Split(Settings.Default.FollowIgnoredApps).Append(name));
            else
                Settings.Default.FollowAskApps = string.Join(";", Split(Settings.Default.FollowAskApps).Append(name));
            Settings.Default.Save();
        }

        public static void Remove(string name)
        {
            Settings.Default.FollowIgnoredApps = Without(Settings.Default.FollowIgnoredApps, name);
            Settings.Default.FollowAskApps = Without(Settings.Default.FollowAskApps, name);
            Settings.Default.Save();
        }

        /// <summary>The name of the sensitive app a window belongs to, or null.</summary>
        public static string Find(IntPtr hwnd)
        {
            var process = ProcessName(hwnd);
            return Names.Find(name => Same(name, process));
        }

        /// <summary>Process name of a window without ".exe"; null if it is gone.</summary>
        public static string ProcessName(IntPtr hwnd)
        {
            GetWindowThreadProcessId(hwnd, out uint id);
            if (id == 0)
                return null;
            try
            {
                using var process = Process.GetProcessById((int)id);
                return process.ProcessName;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return null;
            }
        }

        private static List<string> Split(string names) => names
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(n => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n[..^4] : n)
            .ToList();

        private static string Without(string names, string name) => string.Join(";", Split(names).Where(n => !Same(n, name)));

        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        public static bool Contains(IEnumerable<string> names, string name) => names.Contains(name, StringComparer.OrdinalIgnoreCase);

        #region Win32
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint process);
        #endregion
    }

    /// <summary>
    /// Asks whether a sensitive window may be shared. Not a message box: it never takes the focus from the presenter's
    /// app, and it is excluded from screen capture.
    /// </summary>
    internal sealed class SharePrompt : Form
    {
        private readonly Label question;
        private string app;

        public event Action Accepted;
        public event Action Declined;

        public SharePrompt()
        {
            Text = "ScreenshareHelper";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            BackColor = Color.FromArgb(255, 244, 206);
            ForeColor = Color.Black;
            Padding = new Padding(12);

            question = new Label { AutoSize = true, Font = new Font(Font.FontFamily, 12f, FontStyle.Bold), Margin = new Padding(3) };
            var hint = new Label { AutoSize = true, Text = "You added it to the sensitive apps. It isn't shared until you agree.", Margin = new Padding(3, 3, 3, 9) };
            var share = new Button { AutoSize = true, Text = "Share", UseVisualStyleBackColor = true };
            var decline = new Button { AutoSize = true, Text = "Don't share", UseVisualStyleBackColor = true };
            share.Click += (s, e) => { Hide(); Accepted?.Invoke(); };
            decline.Click += (s, e) => { Hide(); Declined?.Invoke(); };
            var buttons = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right, Margin = Padding.Empty };
            buttons.Controls.AddRange(new Control[] { share, decline });
            var layout = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, Dock = DockStyle.Fill };
            layout.Controls.AddRange(new Control[] { question, hint, buttons });
            Controls.Add(layout);
        }

        /// <summary>Shows the question at the top of the window it is about. Does nothing if it is already shown.</summary>
        public void Ask(string appName, Rectangle window)
        {
            if (Visible && app == appName)
                return;
            app = appName;
            question.Text = $"Share {appName}?";
            Location = new Point(window.X + 40, window.Y + 40); // first onto the right monitor, its DPI sets the size
            Show();
            Location = new Point(window.X + Math.Max(0, (window.Width - Width) / 2), window.Y + 40);
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            SetWindowDisplayAffinity(Handle, WDA_EXCLUDEFROMCAPTURE);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_MOUSEACTIVATE)
            {
                m.Result = (IntPtr)MA_NOACTIVATE;
                return;
            }
            base.WndProc(ref m);
        }

        #region Win32
        private const int WS_EX_TOPMOST = 0x8;
        private const int WS_EX_TOOLWINDOW = 0x80;
        private const int WS_EX_NOACTIVATE = 0x8000000;
        private const int WM_MOUSEACTIVATE = 0x21;
        private const int MA_NOACTIVATE = 3;
        private const uint WDA_EXCLUDEFROMCAPTURE = 0x11;

        [DllImport("user32.dll")]
        private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);
        #endregion
    }
}
