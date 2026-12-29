using CommandLine;
using ScreenshareHelper.Properties;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ScreenshareHelper
{
    static class Program
    {
        /// <summary>
        ///  The main entry point for the application.
        /// </summary>
        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int dwProcessId);
        private const int ATTACH_PARENT_PROCESS = -1;

        public static bool CopyMouse = true;
        public const int Fps = 30;

        [STAThread]
        static void Main(string[] args)
        {
            // this is a WinExe with no console of its own, so attach to the caller's console and rebind stdio for --help/--version/error output.
            if (AttachConsole(ATTACH_PARENT_PROCESS))
            {
                Console.SetOut(new System.IO.StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
                Console.SetError(new System.IO.StreamWriter(Console.OpenStandardError()) { AutoFlush = true });
            }

            using var parser = new Parser(with => with.HelpWriter = Console.Error);
            var parserResult = parser.ParseArguments<Options>(args);
            if (parserResult.Tag == ParserResultType.NotParsed)
                return;

            // one-time virtual camera setup/removal (elevates itself), no UI
            var options = ((Parsed<Options>)parserResult).Value;
            if (options.InstallCamera || options.UninstallCamera)
            {
                Environment.ExitCode = Capture.VirtualCameraSetup.RunSetupCommand(options.InstallCamera);
                return;
            }

            KeepSettingsOfPreviousVersion();

            parserResult.WithParsed(o =>
                {
                    if (!string.IsNullOrEmpty(o.Process))
                        SnapToProcess(o.Process);
                    else if (o.ProcessID.HasValue)
                        SnapToProcess(o.ProcessID.Value);
                    if (!string.IsNullOrEmpty(o.Color))
                    {
                        if (TryParseColor(o.Color, out var color))
                            Settings.Default.BackgroundColor = color;
                        else
                            Console.Error.WriteLine($"Unrecognized --color value '{o.Color}'. Use a named color (e.g. Black, DodgerBlue, Transparent) or a hex code RRGGBB/AARRGGBB (optionally prefixed with '#' or '0x').");
                    }
                }
                );

            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            CopyMouse = Settings.Default.CopyMouse;
            var form = new Form1();
            Application.Run(form);
            form.ReleaseCaptureResources();
        }

        /// <summary>
        /// The settings are stored per version, so the first start after an update would begin with empty ones: take over
        /// those of the previous version. Settings this version has already saved are never overwritten.
        /// </summary>
        private static void KeepSettingsOfPreviousVersion()
        {
            try
            {
                if (!ConfigurationManager.OpenExeConfiguration(ConfigurationUserLevel.PerUserRoamingAndLocal).HasFile)
                    Settings.Default.Upgrade();
            }
            catch (ConfigurationErrorsException ex)
            {
                // e.g. a typo in a user.config edited by hand: start with empty settings instead of not at all
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }

        #region Color parsing
        private static bool TryParseColor(string input, out System.Drawing.Color color)
        {
            color = default;
            var s = input.Trim();
            var hex = s.StartsWith("#") ? s.Substring(1)
                : s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? s.Substring(2)
                : s;

            if ((hex.Length == 6 || hex.Length == 8) && hex.All(Uri.IsHexDigit))
            {
                byte a = 255;
                int offset = 0;
                if (hex.Length == 8)
                {
                    a = Convert.ToByte(hex.Substring(0, 2), 16);
                    offset = 2;
                }
                byte r = Convert.ToByte(hex.Substring(offset, 2), 16);
                byte g = Convert.ToByte(hex.Substring(offset + 2, 2), 16);
                byte b = Convert.ToByte(hex.Substring(offset + 4, 2), 16);
                color = System.Drawing.Color.FromArgb(a, r, g, b);
                return true;
            }

            // named .NET color, e.g. "Black", "DodgerBlue", "Transparent" (case-insensitive)
            if (Enum.TryParse<System.Drawing.KnownColor>(s, true, out var known))
            {
                color = System.Drawing.Color.FromKnownColor(known);
                return true;
            }

            return false;
        }
        #endregion


        #region SnapToProcess
        private static void SnapToProcess(int processID)
        {
            System.Diagnostics.Process p = null;

            try
            {
                p = System.Diagnostics.Process.GetProcessById(processID);
            }
            catch 
            {
                //nothing to do
            }
            if (p != null && p.MainWindowHandle != IntPtr.Zero && TryGetWindowBounds(p.MainWindowHandle, out var bounds))
            {
                Settings.Default.CaptureLocation = bounds.Location;
                Settings.Default.CaptureSize = bounds.Size;
                Settings.Default.Save();
            }
        }

        private static void SnapToProcess(string process)
        {
            //find process
            var p = System.Diagnostics.Process.GetProcessesByName(process).FirstOrDefault();
            if (p != null)
                SnapToProcess(p.Id);
        }
        #endregion

        #region Win32

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int left;
            public int top;
            public int right;
            public int bottom;
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

        private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;

        /// <summary>
        /// Visible bounds of a window without the invisible resize borders that GetWindowRect includes.
        /// Always physical pixels like the capture coordinates, whatever the DPI scaling of its monitor.
        /// </summary>
        public static bool TryGetWindowBounds(IntPtr handle, out System.Drawing.Rectangle bounds)
        {
            bool ok = DwmGetWindowAttribute(handle, DWMWA_EXTENDED_FRAME_BOUNDS, out var rect, Marshal.SizeOf<RECT>()) == 0;
            bounds = ok ? System.Drawing.Rectangle.FromLTRB(rect.left, rect.top, rect.right, rect.bottom) : System.Drawing.Rectangle.Empty;
            return ok;
        }

        #endregion
    }
}
