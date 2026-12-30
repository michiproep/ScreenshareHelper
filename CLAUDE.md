# ScreenshareHelper

Small Windows Forms tool (.NET 10, `net10.0-windows`) that mirrors a chosen screen area into its own window, so users can share just that window in Teams/Zoom instead of a huge ultrawide monitor.

## Layout
- `src/ScreenshareHelper.sln` – solution (single project, no tests yet)
- `src/ScreenshareHelper/Program.cs` – entry point, CLI parsing (CommandLineParser), `--color` parsing, SnapToProcess via Win32/DWM
- `src/ScreenshareHelper/Options.cs` – command line options (`-n`, `-i`, `--color`; hidden `--install-camera`/`--uninstall-camera` used for the elevated restart). Everything else is in the tray menu
- `src/ScreenshareHelper/Form1.cs` – the capture window and mode logic (`AppMode`: Normal / Camera / VirtualMonitor, remembered in settings; window hidden in camera/vmon mode except for "Set area"): timer-driven rendering, mouse pointer mirroring, "Set" button, position persistence
- `src/ScreenshareHelper/AreaProfiles.cs` – areas (absolute desktop coordinates) remembered per monitor layout; checked at start and on `DisplaySettingsChanged` (debounced)
- `src/ScreenshareHelper/NamedAreas.cs` – areas saved under a name (per monitor layout, shared by all modes), name prompt
- `src/ScreenshareHelper/WindowLock.cs` – camera/vmon mode: shared area follows a locked window or whichever window is active (WinEvent hooks, ignore list), global hotkey; the area is temporary, never saved in the settings
- `src/ScreenshareHelper/SensitiveApps.cs` – apps added by the user that following never shares or asks about first, `SharePrompt` (not activated, not captured)
- `src/ScreenshareHelper/TrayIcon.cs` – tray menu: mode switch, Set area, saved areas, window lock / follow, red frame / mouse toggles, Start with Windows (HKCU Run key), Setup (install/uninstall camera and Parsec driver), Exit
- `src/ScreenshareHelper/Capture/` – capture behind `IScreenCapture`: `ResilientCapture` = DXGI Desktop Duplication (Vortice.Direct3D11) with GDI as stand-in, errors are retried (not a permanent fallback); `OwnWindowMask` = normal mode, blanks the tool's own window inside the area
- `src/ScreenshareHelper/VirtualMonitor/` – virtual monitor via the separately installed Parsec Virtual Display Driver (IOCTL add/remove/keep-alive ping), `ParsecDriverSetup` runs Parsec's installer/uninstaller, full-screen form showing its own area
- `src/ScreenshareHelper.VirtualCamera/` – native C++ Media Foundation virtual camera source (COM DLL loaded by the Windows camera service, gets frames from the app via shared memory `Global\ScreenshareHelperVirtualCamera`); not in the .sln, build with MSBuild (`-p:Configuration=Release -p:Platform=x64`), the app copies it to its output if built
- `src/ScreenshareHelper/Properties/Settings.settings` – user settings (capture area, window position, background color); keep `Settings.Designer.cs` in sync
- `.github/workflows/` – `build.yml` (CI on push/PR), `release.yml` (publish + GitHub Release on tag)
- `.github/dependabot.yml` – monthly update PRs for NuGet packages and GitHub Actions

## Build & run
```
dotnet build src
dotnet run --project src/ScreenshareHelper
dotnet publish src/ScreenshareHelper/ScreenshareHelper.csproj -c Release -r win-x64 -p:SelfContained=false -p:PublishSingleFile=true
```
Windows only – the app uses WinForms and P/Invoke (user32, gdi32, dwmapi, kernel32).

## Conventions
- Keep it simple: this is a small single-project tool, no extra frameworks.
- Win32 interop lives next to the code that uses it (`#region Win32`).
- New CLI options: add to `Options.cs`, wire up in `Program.Main`, and document in `readme.md` under "Command Line Options".
- Release binaries are built by CI, never commit `bin/` output.
- Improvement ideas are collected in `Todo.md`; tick items off there when implementing them.
- Changes go through PRs as described in `CONTRIBUTING.md` (branch protection, test checklist, rules for AI agents).
