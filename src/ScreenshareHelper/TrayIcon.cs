using System;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;
using ScreenshareHelper.Capture;
using ScreenshareHelper.VirtualMonitor;

namespace ScreenshareHelper
{
    /// <summary>Tray icon with the mode switch, "Set area", options and the setup of camera and virtual monitor driver.</summary>
    internal sealed class TrayIcon : IDisposable
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValue = "ScreenshareHelper";

        private readonly Form1 owner;
        private readonly NotifyIcon icon;
        private readonly ToolStripMenuItem normal, camera, virtualMonitor, setArea, areas, lockWindow, followWindow, sensitive, areaFrame, mouse, autostart;
        private readonly ToolStripMenuItem installCamera, uninstallCamera, installDriver, uninstallDriver;
        private string lastArea; // name of the saved area picked or saved last
        private Action balloonAction; // what clicking the current notification does
        private bool driverWarning;
        private Icon warningIcon;

        public TrayIcon(Form1 owner)
        {
            this.owner = owner;

            normal = new ToolStripMenuItem("Normal (share the window)", null, (s, e) => owner.ApplyMode(AppMode.Normal));
            camera = new ToolStripMenuItem("Virtual camera", null, (s, e) => owner.ApplyMode(AppMode.Camera));
            virtualMonitor = new ToolStripMenuItem("Virtual monitor", null, (s, e) => owner.ApplyMode(AppMode.VirtualMonitor));
            setArea = new ToolStripMenuItem("Set area...", null, (s, e) => owner.BeginSetArea());
            areas = new ToolStripMenuItem("Areas");
            lockWindow = new ToolStripMenuItem("Lock onto active window", null, (s, e) => owner.ToggleWindowLock()) { ShortcutKeyDisplayString = WindowLock.HotkeyText };
            followWindow = new ToolStripMenuItem("Follow active window", null, (s, e) => owner.ToggleFollowing());
            sensitive = new ToolStripMenuItem("Sensitive apps");
            areaFrame = new ToolStripMenuItem("Red frame around the area", null, (s, e) => owner.ShowAreaFrame = !owner.ShowAreaFrame);
            mouse = new ToolStripMenuItem("Mouse pointer", null, (s, e) => owner.CopyMouse = !owner.CopyMouse);
            autostart = new ToolStripMenuItem("Start with Windows", null, (s, e) => Autostart = !Autostart);

            installCamera = new ToolStripMenuItem("Install virtual camera", null, (s, e) => owner.InstallCamera());
            uninstallCamera = new ToolStripMenuItem("Uninstall virtual camera", null, (s, e) => owner.UninstallCamera());
            installDriver = new ToolStripMenuItem("Install virtual monitor driver (Parsec)", null, async (s, e) =>
            {
                if (owner.DriverNeedsRepair)
                    await owner.RepairDriverAsync(switchToVirtualMonitor: false);
                else
                    await owner.InstallDriverAsync(switchToVirtualMonitor: false);
            });
            uninstallDriver = new ToolStripMenuItem("Uninstall virtual monitor driver (Parsec)", null, async (s, e) => await owner.UninstallDriverAsync());
            var setup = new ToolStripMenuItem("Setup");
            setup.DropDownItems.AddRange(new ToolStripItem[] { installCamera, uninstallCamera, new ToolStripSeparator(), installDriver, uninstallDriver });

            var menu = new ContextMenuStrip();
            menu.Items.AddRange(new ToolStripItem[]
            {
                normal, camera, virtualMonitor, new ToolStripSeparator(),
                setArea, areas, lockWindow, followWindow, sensitive, areaFrame, mouse, new ToolStripSeparator(),
                autostart, setup, new ToolStripSeparator(),
                new ToolStripMenuItem("Exit", null, (s, e) => owner.ExitApp())
            });
            menu.Opening += (s, e) => UpdateItems();

            icon = new NotifyIcon
            {
                Icon = owner.Icon,
                Text = "ScreenshareHelper",
                ContextMenuStrip = menu,
                Visible = true
            };
            icon.DoubleClick += (s, e) =>
            {
                menu.Close(); // opened by the first click
                owner.BeginSetArea();
            };
            icon.MouseClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Left)
                    ShowMenu();
            };
            icon.BalloonTipClicked += (s, e) =>
            {
                var action = balloonAction;
                balloonAction = null;
                action?.Invoke();
            };
        }

        /// <summary>Opens the menu like a right click does (positioned at the tray, closes when clicking elsewhere).</summary>
        private void ShowMenu() =>
            typeof(NotifyIcon).GetMethod("ShowContextMenu", BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(icon, null);

        private void UpdateItems()
        {
            var mode = owner.Mode;
            normal.Checked = mode == AppMode.Normal;
            camera.Checked = mode == AppMode.Camera;
            virtualMonitor.Checked = mode == AppMode.VirtualMonitor;
            UpdateAreas();
            UpdateSensitiveApps();
            lockWindow.Checked = owner.WindowLocked;
            followWindow.Checked = owner.FollowingWindow;
            lockWindow.Enabled = followWindow.Enabled = owner.CanLockWindow;
            areaFrame.Checked = owner.ShowAreaFrame;
            areaFrame.Enabled = mode == AppMode.VirtualMonitor;
            mouse.Checked = owner.CopyMouse;
            autostart.Checked = Autostart;

            var cameraStatus = VirtualCameraSetup.GetStatus();
            camera.Enabled = cameraStatus != VirtualCameraSetupStatus.NotSupported;
            installCamera.Text = cameraStatus == VirtualCameraSetupStatus.NeedsUpdate ? "Update virtual camera" : "Install virtual camera";
            installCamera.Enabled = cameraStatus is VirtualCameraSetupStatus.NotInstalled or VirtualCameraSetupStatus.NeedsUpdate;
            uninstallCamera.Enabled = !string.IsNullOrEmpty(VirtualCameraSetup.RegisteredDllPath);

            bool busy = owner.Busy;
            normal.Enabled &= !busy;
            camera.Enabled &= !busy;
            virtualMonitor.Enabled = !busy;
            bool needsRepair = owner.DriverNeedsRepair;
            installDriver.Text = needsRepair ? "Repair virtual monitor driver (Parsec)" : "Install virtual monitor driver (Parsec)";
            installDriver.Enabled = !busy && (needsRepair || !ParsecDriverSetup.IsInstalled);
            uninstallDriver.Enabled = !busy && ParsecDriverSetup.CanUninstall;
        }

        /// <summary>One entry per saved area of this monitor layout, then the ones to manage them.</summary>
        private void UpdateAreas()
        {
            areas.Enabled = !owner.Busy;
            ClearItems(areas);

            var saved = NamedAreas.Current();
            // only one gets the check mark, even if the same area is saved under several names
            var active = saved.Where(a => a.area == owner.SharedArea).Select(a => a.name).ToList();
            var activeName = active.Contains(lastArea) ? lastArea : active.FirstOrDefault();
            var rename = new ToolStripMenuItem("Rename") { Enabled = saved.Count > 0 };
            var delete = new ToolStripMenuItem("Delete") { Enabled = saved.Count > 0 };
            foreach (var (name, area) in saved)
            {
                var text = name.Replace("&", "&&");
                areas.DropDownItems.Add(new ToolStripMenuItem(text, null, (s, e) =>
                {
                    lastArea = name;
                    owner.UseNamedArea(area);
                }) { Checked = name == activeName });
                rename.DropDownItems.Add(text, null, (s, e) =>
                {
                    if (NamedAreas.AskForName("Rename area", name) is not string newName)
                        return;
                    NamedAreas.Rename(name, newName);
                    if (name == lastArea)
                        lastArea = newName;
                });
                delete.DropDownItems.Add(text, null, (s, e) =>
                {
                    if (MessageBox.Show($"Delete the area \"{name}\"?", "ScreenshareHelper", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                        NamedAreas.Delete(name);
                });
            }
            if (saved.Count > 0)
                areas.DropDownItems.Add(new ToolStripSeparator());

            var current = owner.SharedArea; // a locked window can be saved, too
            areas.DropDownItems.Add(new ToolStripMenuItem("Save current area as...", null, (s, e) =>
            {
                if (NamedAreas.AskForName("Save area") is string name)
                    NamedAreas.Save(lastArea = name, current);
            }) { Enabled = current.Width > 0 && current.Height > 0 });
            areas.DropDownItems.AddRange(new ToolStripItem[] { rename, delete });
        }

        /// <summary>Apps that following never shares (checked) or only after asking, see <see cref="SensitiveApps"/>.</summary>
        private void UpdateSensitiveApps()
        {
            ClearItems(sensitive);

            var names = SensitiveApps.Names;
            var remove = new ToolStripMenuItem("Remove") { Enabled = names.Count > 0 };
            if (names.Count > 0)
                sensitive.DropDownItems.Add(new ToolStripMenuItem("When following, never share (unchecked: ask first):") { Enabled = false });
            foreach (var name in names)
            {
                bool never = SensitiveApps.IsNeverShared(name);
                sensitive.DropDownItems.Add(new ToolStripMenuItem(name, null, (s, e) => SensitiveApps.Set(name, !never)) { Checked = never });
                remove.DropDownItems.Add(name, null, (s, e) => SensitiveApps.Remove(name));
            }
            if (names.Count > 0)
                sensitive.DropDownItems.Add(new ToolStripSeparator());

            var active = owner.LastActiveApp;
            sensitive.DropDownItems.Add(new ToolStripMenuItem(active == null ? "Add active app" : $"Add active app ({active})", null, (s, e) => SensitiveApps.Set(active, neverShare: true))
            { Enabled = active != null && !SensitiveApps.Contains(names, active) });
            sensitive.DropDownItems.Add(remove);
        }

        private static void ClearItems(ToolStripMenuItem menu)
        {
            // Dispose also removes them from the menu, Clear would not dispose them
            foreach (var old in menu.DropDownItems.Cast<ToolStripItem>().ToList())
                old.Dispose();
        }

        public void ShowInfo(string text)
        {
            balloonAction = null;
            icon.ShowBalloonTip(5000, "ScreenshareHelper", text, ToolTipIcon.Info);
        }

        /// <summary>A notification that runs <paramref name="onClick"/> when clicked: unlike a dialog it doesn't interrupt a presentation.</summary>
        public void ShowAction(string text, Action onClick)
        {
            // not cleared on BalloonTipClosed: that arrives late, also for a balloon replaced by this one
            balloonAction = onClick;
            icon.ShowBalloonTip(15000, "ScreenshareHelper", text, ToolTipIcon.Warning);
        }

        /// <summary>Marks the tray icon with a warning sign while the virtual monitor driver is not working.</summary>
        public void SetDriverWarning(bool on)
        {
            if (!on)
                balloonAction = null;
            if (on == driverWarning)
                return;
            driverWarning = on;
            warningIcon ??= CreateWarningIcon(owner.Icon);
            icon.Icon = on ? warningIcon : owner.Icon;
            icon.Text = on ? "ScreenshareHelper - Parsec driver not working" : "ScreenshareHelper";
        }

        private static Icon CreateWarningIcon(Icon appIcon)
        {
            var size = SystemInformation.SmallIconSize;
            using var bitmap = new Bitmap(size.Width, size.Height);
            using (var graphics = Graphics.FromImage(bitmap))
            using (var app = new Icon(appIcon, size))
            using (var warning = SystemIcons.GetStockIcon(StockIconId.Warning, StockIconOptions.SmallIcon))
            {
                graphics.DrawIcon(app, new Rectangle(Point.Empty, size));
                int badge = size.Width * 5 / 8;
                graphics.DrawIcon(warning, new Rectangle(size.Width - badge, size.Height - badge, badge, badge));
            }
            var handle = bitmap.GetHicon();
            try
            {
                return (Icon)Icon.FromHandle(handle).Clone();
            }
            finally
            {
                DestroyIcon(handle);
            }
        }

        private static bool Autostart
        {
            get
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return key?.GetValue(RunValue) != null;
            }
            set
            {
                using var key = Registry.CurrentUser.CreateSubKey(RunKey);
                if (value)
                    key.SetValue(RunValue, $"\"{Environment.ProcessPath}\"");
                else
                    key.DeleteValue(RunValue, throwOnMissingValue: false);
            }
        }

        public void Dispose()
        {
            icon.Visible = false;
            icon.ContextMenuStrip?.Dispose();
            icon.Dispose();
            warningIcon?.Dispose();
        }

        #region Win32
        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr handle);
        #endregion
    }
}
