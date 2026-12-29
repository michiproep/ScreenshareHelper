using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using ScreenshareHelper.Properties;
using ScreenshareHelper.VirtualMonitor;

namespace ScreenshareHelper
{
    /// <summary>
    /// Locks the shared area onto a window: <see cref="Area"/> follows it while it moves or resizes, until it is released,
    /// closed or minimised. With <see cref="Following"/> it switches to whatever app window becomes active.
    /// Also owns the global hotkey. The area is temporary and never written to the settings.
    /// What is captured is the screen area of the window, so anything lying on top of it is shared as well.
    /// </summary>
    internal sealed class WindowLock : NativeWindow, IDisposable
    {
        public const string HotkeyText = "Ctrl+Alt+Shift+W";

        private const int UpdateIntervalMs = 100; // at most 10 updates/s while the window is dragged
        private const int CheckIntervalMs = 1000; // safety net in case an event got lost
        private const int FollowDelayMs = 400; // don't switch while flipping through windows with Alt+Tab

        /// <summary>
        /// Following never switches to these processes: meeting apps would show themselves (endless mirror), and the
        /// Windows password prompt and password managers are nobody's business.
        /// Users can add more in <see cref="Settings.FollowIgnoredApps"/>.
        /// </summary>
        private static readonly string[] IgnoredApps =
        {
            "ms-teams", "Teams", "Zoom", "CiscoCollabHost", "webexmta", "atmgr",
            "CredentialUIBroker", "KeePass", "KeePassXC", "1Password", "Bitwarden", "LastPass"
        };

        private readonly System.Windows.Forms.Timer updateTimer = new System.Windows.Forms.Timer { Interval = CheckIntervalMs };
        private readonly System.Windows.Forms.Timer followTimer = new System.Windows.Forms.Timer { Interval = FollowDelayMs };
        private readonly WinEventProc winEventProc; // keeps the delegate alive while the hooks use it
        private IntPtr foregroundHook;
        private IntPtr[] windowHooks = Array.Empty<IntPtr>();
        private IntPtr window;
        private IntPtr lastActiveWindow;
        private bool hotkeyRegistered;

        /// <summary>The locked window moved, or it is gone (then <see cref="IsLocked"/> is false).</summary>
        public event Action AreaChanged;

        public event Action HotkeyPressed;

        public WindowLock()
        {
            CreateHandle(new CreateParams { Parent = HWND_MESSAGE });
            winEventProc = OnWinEvent;
            updateTimer.Tick += (s, e) => UpdateArea();
            followTimer.Tick += (s, e) => FollowActiveWindow();
        }

        public bool IsLocked => window != IntPtr.Zero;

        /// <summary>Switches to the active window automatically. Also true while nothing is locked (yet).</summary>
        public bool Following { get; private set; }

        /// <summary>While this returns true, following keeps the current window; afterwards it goes on with the active one.</summary>
        public Func<bool> FollowPaused { get; set; } = () => false;

        /// <summary>Visible bounds of the locked window (physical pixels), clipped to its monitor. Empty if not locked.</summary>
        public Rectangle Area { get; private set; }

        /// <summary>
        /// For the hotkey: locks onto the active window, or releases the lock if that is the locked one already.
        /// While following it always goes back to the fixed area: the active window may be an ignored app.
        /// False if the active window can't be shared (desktop, taskbar, our own windows, ...); the lock stays as it is.
        /// </summary>
        public bool ToggleActiveWindow()
        {
            if (Following)
            {
                Release();
                return true;
            }
            var active = FindShareable(GetForegroundWindow());
            if (active == IntPtr.Zero)
                return false;
            if (active != window)
                return Lock(active);
            Release();
            return true;
        }

        /// <summary>
        /// For the tray menu: locks onto the window that was active before the menu was opened.
        /// While following it stays on the followed window instead (false if there is none) and ends following.
        /// </summary>
        public bool LockLastActiveWindow()
        {
            if (!Following)
                return Lock(lastActiveWindow);
            Following = false; // not the last active window, that may be an ignored app
            return IsLocked;
        }

        /// <summary>Follows the active window, starting with the one that was active before the tray menu was opened.</summary>
        public void StartFollowing()
        {
            Following = true;
            if (!IsIgnored(lastActiveWindow))
                Lock(lastActiveWindow);
            followTimer.Start();
        }

        /// <summary>
        /// Runs all the time while following, not only after a window was activated: a window that comes back from the
        /// virtual monitor was active all along. Activating a window restarts the timer, that is the delay.
        /// </summary>
        private void FollowActiveWindow()
        {
            if (!Following)
                followTimer.Stop();
            if (!Following || FollowPaused())
                return;
            // an ignored app or no app window at all (taskbar, Start menu, ...): keep showing the last window
            var active = FindShareable(GetForegroundWindow());
            if (active == IntPtr.Zero || active == window || IsIgnored(active) || !Lock(active))
                return;
            AreaChanged?.Invoke();
        }

        private static bool IsIgnored(IntPtr hwnd)
        {
            GetWindowThreadProcessId(hwnd, out uint processId);
            string name;
            try
            {
                using var process = Process.GetProcessById((int)processId);
                name = process.ProcessName;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return true; // already gone
            }
            return IgnoredApps
                .Concat(Settings.Default.FollowIgnoredApps.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .Any(app => string.Equals(name, app.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? app[..^4] : app, StringComparison.OrdinalIgnoreCase));
        }

        private bool Lock(IntPtr newWindow)
        {
            if (!TryGetArea(newWindow, out var area))
                return false;
            Unlock();
            window = newWindow;
            Area = area;

            uint thread = GetWindowThreadProcessId(window, out uint process);
            windowHooks = new[]
            {
                SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE, IntPtr.Zero, winEventProc, process, thread, 0),
                SetWinEventHook(EVENT_OBJECT_DESTROY, EVENT_OBJECT_HIDE, IntPtr.Zero, winEventProc, process, thread, 0),
                SetWinEventHook(EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZESTART, IntPtr.Zero, winEventProc, process, thread, 0),
                // another virtual desktop; for all processes, because it is the shell that cloaks the window
                SetWinEventHook(EVENT_OBJECT_CLOAKED, EVENT_OBJECT_CLOAKED, IntPtr.Zero, winEventProc, 0, 0, 0),
            };
            updateTimer.Interval = CheckIntervalMs;
            updateTimer.Start();
            return true;
        }

        /// <summary>Back to the fixed area, also ends following. Does not raise <see cref="AreaChanged"/>.</summary>
        public void Release()
        {
            Following = false;
            Unlock();
        }

        private void Unlock()
        {
            updateTimer.Stop();
            foreach (var hook in windowHooks)
                UnhookWinEvent(hook);
            windowHooks = Array.Empty<IntPtr>();
            window = IntPtr.Zero;
            Area = Rectangle.Empty;
        }

        private void OnWinEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            if (idObject != OBJID_WINDOW || idChild != 0)
                return;

            if (eventType == EVENT_SYSTEM_FOREGROUND)
            {
                var active = FindShareable(hwnd);
                if (active != IntPtr.Zero)
                    lastActiveWindow = active;
                if (Following)
                {
                    followTimer.Stop();
                    followTimer.Start();
                }
                return;
            }

            if (hwnd != window || !IsLocked)
                return;
            if (eventType is EVENT_OBJECT_DESTROY or EVENT_OBJECT_HIDE or EVENT_SYSTEM_MINIMIZESTART or EVENT_OBJECT_CLOAKED)
            {
                // right away: whatever is behind the window would be shared otherwise
                Unlock();
                AreaChanged?.Invoke();
            }
            else if (updateTimer.Interval != UpdateIntervalMs)
                updateTimer.Interval = UpdateIntervalMs; // restarts the timer; further events until then are covered by it
        }

        private void UpdateArea()
        {
            updateTimer.Interval = CheckIntervalMs;
            if (!TryGetArea(window, out var area))
                Unlock();
            else if (area == Area)
                return;
            else
                Area = area;
            AreaChanged?.Invoke();
        }

        /// <summary>The app window <paramref name="hwnd"/> belongs to (a dialog belongs to its owner), or zero if it can't be shared.</summary>
        private static IntPtr FindShareable(IntPtr hwnd)
        {
            var root = GetAncestor(hwnd, GA_ROOT);
            // not GA_ROOTOWNER: it only finds the owner of WS_POPUP windows, e.g. not of WinForms dialogs
            var main = root;
            while ((GetWindowLong(main, GWL_EXSTYLE) & WS_EX_APPWINDOW) == 0) // owned, but a window of its own (like Alt+Tab)
            {
                var owner = GetWindow(main, GW_OWNER);
                if (owner == IntPtr.Zero)
                    break;
                main = owner;
            }
            if (TryGetArea(main, out _))
                return main;
            // some apps own their windows by an invisible one
            return TryGetArea(root, out _) ? root : IntPtr.Zero;
        }

        /// <summary>The area to share for a window. False if it is not a visible app window (roughly what Alt+Tab shows) on a real monitor.</summary>
        private static bool TryGetArea(IntPtr hwnd, out Rectangle area)
        {
            area = Rectangle.Empty;
            if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd) || IsIconic(hwnd))
                return false;
            GetWindowThreadProcessId(hwnd, out uint process);
            if (process == Environment.ProcessId)
                return false;
            // desktop, taskbar, tooltips, toolbars, ...
            int style = GetWindowLong(hwnd, GWL_EXSTYLE);
            if ((style & WS_EX_TOOLWINDOW) != 0 && (style & WS_EX_APPWINDOW) == 0)
                return false;
            // Start menu, search, notification center; Alt+Tab and task view
            var className = new StringBuilder(256);
            GetClassName(hwnd, className, className.Capacity);
            if (className.ToString() is "Windows.UI.Core.CoreWindow" or "XamlExplorerHostIslandWindow")
                return false;
            // on another virtual desktop
            if (DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return false;
            if (!Program.TryGetWindowBounds(hwnd, out var bounds))
                return false;

            // only the monitor under the center is captured
            var center = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
            area = Rectangle.Intersect(bounds, Screen.FromPoint(center).Bounds);
            if (area.Width <= 0 || area.Height <= 0)
                return false;
            // the virtual monitor would show itself
            return !ParsecVirtualDisplay.AttachedDisplays().Any(d => ParsecVirtualDisplay.IsVirtualMonitor(d.monitorId) && d.bounds.Contains(center));
        }

        #region Hotkey
        /// <summary>
        /// Registers or unregisters the global hotkey and starts or stops watching the active window.
        /// False if another app uses the hotkey already; the tray menu works anyway.
        /// </summary>
        public bool Enable(bool enable)
        {
            if (enable && foregroundHook == IntPtr.Zero)
            {
                // the tray menu takes the focus, so remember which window was active before
                foregroundHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, winEventProc, 0, 0, WINEVENT_SKIPOWNPROCESS);
                lastActiveWindow = FindShareable(GetForegroundWindow());
            }
            else if (!enable && foregroundHook != IntPtr.Zero)
            {
                UnhookWinEvent(foregroundHook);
                foregroundHook = IntPtr.Zero;
                lastActiveWindow = IntPtr.Zero;
            }

            if (enable && !hotkeyRegistered)
                hotkeyRegistered = RegisterHotKey(Handle, HotkeyId, MOD_CONTROL | MOD_ALT | MOD_SHIFT | MOD_NOREPEAT, (uint)Keys.W);
            else if (!enable && hotkeyRegistered)
                hotkeyRegistered = !UnregisterHotKey(Handle, HotkeyId);
            return !enable || hotkeyRegistered;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY)
                HotkeyPressed?.Invoke();
            else
                base.WndProc(ref m);
        }
        #endregion

        public void Dispose()
        {
            Release();
            updateTimer.Dispose();
            followTimer.Dispose();
            Enable(false);
            DestroyHandle();
        }

        #region Win32
        private static readonly IntPtr HWND_MESSAGE = new IntPtr(-3);
        private const int HotkeyId = 1;
        private const int WM_HOTKEY = 0x312;
        private const uint MOD_ALT = 0x1;
        private const uint MOD_CONTROL = 0x2;
        private const uint MOD_SHIFT = 0x4;
        private const uint MOD_NOREPEAT = 0x4000;

        private const uint EVENT_SYSTEM_FOREGROUND = 0x3;
        private const uint EVENT_SYSTEM_MINIMIZESTART = 0x16;
        private const uint EVENT_OBJECT_DESTROY = 0x8001;
        private const uint EVENT_OBJECT_HIDE = 0x8003;
        private const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
        private const uint EVENT_OBJECT_CLOAKED = 0x8017;
        private const uint WINEVENT_SKIPOWNPROCESS = 0x2;
        private const int OBJID_WINDOW = 0;

        private const uint GA_ROOT = 2;
        private const uint GW_OWNER = 4;
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOOLWINDOW = 0x80;
        private const int WS_EX_APPWINDOW = 0x40000;
        private const int DWMWA_CLOAKED = 14;

        private delegate void WinEventProc(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

        [DllImport("user32.dll")]
        private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module, WinEventProc proc, uint process, uint thread, uint flags);

        [DllImport("user32.dll")]
        private static extern bool UnhookWinEvent(IntPtr hook);

        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);

        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hWnd, uint flags);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint command);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint process);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int index);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder className, int maxCount);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hWnd, int attribute, out int value, int size);
        #endregion
    }
}
