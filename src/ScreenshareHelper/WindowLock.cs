using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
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
        /// Windows password prompt and password managers are nobody's business. See also <see cref="SensitiveApps"/>.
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

        // following: a sensitive window that became active, but is not shared (yet)
        private readonly SharePrompt prompt = new SharePrompt();
        private IntPtr blockedWindow;
        private string blockedApp;
        // the user's answers count for all windows of an app, until another app is shared
        private string approvedApp;
        private readonly HashSet<string> declinedApps = new HashSet<string>();

        /// <summary>The locked window moved, or it is gone (then <see cref="IsLocked"/> is false).</summary>
        public event Action AreaChanged;

        public event Action HotkeyPressed;

        public WindowLock()
        {
            CreateHandle(new CreateParams { Parent = HWND_MESSAGE });
            winEventProc = OnWinEvent;
            updateTimer.Tick += (s, e) => UpdateArea();
            followTimer.Tick += (s, e) => FollowTimer_Tick();
            prompt.Accepted += Prompt_Accepted;
            prompt.Declined += () => declinedApps.Add(blockedApp);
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
            StopFollowing(); // not the last active window, that may be an ignored app
            return IsLocked;
        }

        /// <summary>Follows the active window, starting with the one that was active before the tray menu was opened.</summary>
        public void StartFollowing()
        {
            Following = true;
            Follow(lastActiveWindow);
            followTimer.Start();
        }

        private void StopFollowing()
        {
            Following = false;
            approvedApp = null;
            declinedApps.Clear();
            Unblock();
        }

        /// <summary>
        /// Runs all the time while following, not only after a window was activated: a window that comes back from the
        /// virtual monitor was active all along. Activating a window restarts the timer, that is the delay.
        /// </summary>
        private void FollowTimer_Tick()
        {
            if (!Following)
            {
                followTimer.Stop();
                return;
            }
            if (FollowPaused())
                return;
            // the blocked window was closed, or the user removed the app from the list
            if (blockedWindow != IntPtr.Zero && (!IsOnScreen(blockedWindow) || SensitiveApps.Find(blockedWindow) == null))
                Unblock();
            Follow(FindShareable(GetForegroundWindow()));
        }

        /// <summary>Switches to <paramref name="active"/>, unless it is ignored (then the last window stays) or sensitive (then it is blocked).</summary>
        private void Follow(IntPtr active)
        {
            if (active == IntPtr.Zero || IsIgnored(active))
                return;
            var app = SensitiveApps.Find(active);
            if (app != null && !IsApproved(app))
            {
                Block(active, app);
                if (declinedApps.Contains(app) || SensitiveApps.IsNeverShared(app))
                    prompt.Hide();
                else if (Program.TryGetWindowBounds(active, out var bounds))
                    prompt.Ask(app, bounds);
                return;
            }

            approvedApp = app;
            declinedApps.Clear();
            Unblock();
            if (active != window && Lock(active))
                AreaChanged?.Invoke();
        }

        // the user can change it while the app is shared
        private bool IsApproved(string app) => app == approvedApp && !SensitiveApps.IsNeverShared(app);

        private void Block(IntPtr hwnd, string app)
        {
            blockedWindow = hwnd;
            blockedApp = app;
        }

        private void Unblock()
        {
            blockedWindow = IntPtr.Zero;
            blockedApp = null;
            prompt.Hide();
        }

        private void Prompt_Accepted()
        {
            var accepted = blockedWindow;
            approvedApp = blockedApp;
            declinedApps.Clear();
            Unblock();
            if (Following && accepted != window && Lock(accepted))
                AreaChanged?.Invoke();
        }

        /// <summary>
        /// True while the blocked app has a window in the shared area: the picture has to be frozen, because the area is
        /// captured from the screen. Counts all its windows and dialogs.
        /// </summary>
        public bool MustFreeze(Rectangle sharedArea)
        {
            if (blockedWindow == IntPtr.Zero)
                return false;
            bool found = false;
            GetWindowThreadProcessId(blockedWindow, out uint blockedProcess);
            EnumWindows((hwnd, _) =>
            {
                GetWindowThreadProcessId(hwnd, out uint process);
                found = process == blockedProcess && IsOnScreen(hwnd)
                    && Program.TryGetWindowBounds(hwnd, out var bounds) && bounds.IntersectsWith(sharedArea);
                return !found;
            }, IntPtr.Zero);
            return found;
        }

        private static bool IsOnScreen(IntPtr hwnd) => IsWindowVisible(hwnd) && !IsIconic(hwnd)
            && !(DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0);

        /// <summary>Process name of the last active app window, or null. Ignored apps don't count.</summary>
        public string LastActiveApp => IsIgnored(lastActiveWindow) ? null : SensitiveApps.ProcessName(lastActiveWindow);

        private static bool IsIgnored(IntPtr hwnd)
        {
            var process = SensitiveApps.ProcessName(hwnd);
            return process == null || SensitiveApps.Contains(IgnoredApps, process);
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
            StopFollowing();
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
                    // right away, the question comes after the delay; also windows that can't be shared themselves
                    BlockIfSensitive(active != IntPtr.Zero ? active : FindMain(hwnd));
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

        /// <summary>Blocks a sensitive window that is not approved.</summary>
        private void BlockIfSensitive(IntPtr hwnd)
        {
            var app = hwnd == IntPtr.Zero || IsIgnored(hwnd) ? null : SensitiveApps.Find(hwnd);
            if (app != null && !IsApproved(app))
                Block(hwnd, app);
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

        /// <summary>The window that owns a dialog, or the window itself.</summary>
        private static IntPtr FindMain(IntPtr hwnd)
        {
            // not GA_ROOTOWNER: it only finds the owner of WS_POPUP windows, e.g. not of WinForms dialogs
            while ((GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_APPWINDOW) == 0) // owned, but a window of its own (like Alt+Tab)
            {
                var owner = GetWindow(hwnd, GW_OWNER);
                if (owner == IntPtr.Zero)
                    break;
                hwnd = owner;
            }
            return hwnd;
        }

        /// <summary>The app window <paramref name="hwnd"/> belongs to (a dialog belongs to its owner), or zero if it can't be shared.</summary>
        private static IntPtr FindShareable(IntPtr hwnd)
        {
            var root = GetAncestor(hwnd, GA_ROOT);
            var main = FindMain(root);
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
            prompt.Dispose();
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

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);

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
