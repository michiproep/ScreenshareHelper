# ScreenshareHelper
The intension of this small tool is to help people who work with large monitors to only share a portion of their screen in video conference tool (e.g. Teams, Zooms).
The problem came up when I got my 49'' monitor. Next time, I had to share my screen in a teams call and nobody could read anything from my screen because it scaled down too small.
Sharing a single window did the work for a while but when I work with collegues I usually need to switch between different apps a lot.
Also, using a virtual camera which can stream just an area of my screen did not work as desired.
So, I came up with this little tool. It's not perfect yet but it works for me.
I also use FancyZones from Microsoft's PowerToys which - together with this tool - makes it quite easy to get this done.

## Prerequisites
This tool is built on .NET 10 Windows Forms, so you need the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) installed up front.

## Download

Download the latest zip from the [releases page](https://github.com/michiproep/ScreenshareHelper/releases/latest).
Use `win-x64` (most PCs) or `win-x86`.

To update, close the tool and unzip the new version into the same folder: your settings are kept. In another folder it starts with empty settings.

## How to use the tool?
1. Start ScreenshareHelper.exe => Transparent window appears
2. Position the window over the area you want to share (Drag, Resize)
3. Click the "set" button
4. Done!
5. Now you can share this window via your meeting tool and put your other windows in that area.

> I usually use FancyZones to snap the tool and the content I want share in a Zone.
> This works for me, at least.

>I also pinned a link to the tool to my taskbar. This way, it's a single click for to get it up and running since it remembers it's last position and it's last capture area.

You can actually move the tool to another screen (if you wish and got one) - once you set the capture area with the set-button. This way you can actually see what's happening.
If the window overlaps the capture area, that part of the picture stays gray. Otherwise it would show itself over and over again. Where other windows lie on top of it, they are shown as usual.

## Tray icon & modes
The tool has an icon in the notification area (tray); left- or right-click it for the menu. The menu switches between three modes; the tool remembers the mode and starts in it next time:

- **Normal (share the window)**: as described above, the window mirrors the capture area and you share the window.
- **Virtual camera**: no window; the capture area is a webcam (see [Virtual camera](#virtual-camera)).
- **Virtual monitor**: no window; the area is shown on an extra (virtual) monitor that you share (see [Virtual monitor](#virtual-monitor)).

More in the menu:
- **Set area...** (or double-click the icon): shows the window so you can place it over the area to share, then click **Set** (or **Cancel**). In camera and virtual monitor mode the window disappears again afterwards and is never visible in the camera or on the virtual monitor.
- **Areas**: save areas under a name and switch between them, see [Saved areas](#saved-areas).
- **Lock onto active window** (camera and virtual monitor mode, **Ctrl+Alt+Shift+W**): share a window instead of the fixed area, see [Lock onto a window](#lock-onto-a-window).
- **Follow active window** (camera and virtual monitor mode): always share the window you are working in, see [Follow the active window](#follow-the-active-window).
- **Red frame around the area** (virtual monitor mode): turn the frame that marks the shared area on or off.
- **Mouse pointer**: draw the mouse pointer into the shared image or not (e.g. Google Meet draws its own).
- **Start with Windows**: start the tool when you log in.
- **Setup**: install or uninstall the virtual camera and the virtual monitor driver.
- **Exit**.

### Saved areas
If you regularly share different areas, e.g. one for PowerPoint and one for coding, save each one under a name: set the area, then choose **Areas** > **Save current area as...** in the tray menu. From then on a click on the name switches to it, without changing anything in your meeting tool. The menu also has entries to rename and delete areas.

The saved areas work in all modes, but each monitor setup has its own ones. Picking one ends locking onto a window and following. In normal mode the shared window gets the size of the area, and it moves there too unless you have put it somewhere else. If a window is locked, **Save current area as...** saves its current position and size.

### Lock onto a window
In camera and virtual monitor mode you can temporarily share a single window instead of the fixed area, without changing anything in your meeting tool. Press **Ctrl+Alt+Shift+W** (or use **Lock onto active window** in the tray menu):

- The shared area jumps to the active window and follows it while you move or resize it. The red frame follows too (virtual monitor mode), and the tray menu shows a check mark.
- Press the hotkey in another window to switch to that one.
- Press it again in the locked window to go back to the fixed area. This also happens when the window is closed or minimized, or is no longer visible (e.g. on another virtual desktop).

The fixed area stays as you set it. With the **Auto** resolution the virtual monitor keeps its current resolution while a window is locked.

> **Privacy:** the tool shares the *screen area* of the window, not the window itself. Anything on top of it is shared as well: other windows, menus, notifications, a password manager popup. Only the monitor that shows the center of the window is captured, so a window that spans two monitors is cut off.

### Follow the active window
If you jump between several windows, turn on **Follow active window** in the tray menu (camera and virtual monitor mode). The shared area then switches to whatever app window you activate, after a short delay so that flipping through windows with Alt+Tab doesn't show them all. Dialogs belong to their main window and don't change the area.

- Meeting apps (Teams, Zoom, Webex), password managers (KeePass, KeePassXC, 1Password, Bitwarden, LastPass), the taskbar, the Start menu and the like are ignored: the last window stays shared while you use them.
- **Ctrl+Alt+Shift+W** ends following and goes back to the fixed area; **Lock onto active window** in the tray menu ends it and stays on the window.
- When the window is closed or minimized, the fixed area is shown until you activate another one.
- Following is always off after starting the tool or switching the mode.

> **Privacy:** every other window you click on is shared, e.g. your mail, unless you add its app to the [sensitive apps](#sensitive-apps). Other windows on top of the shared one are visible too, see the note above.

#### Sensitive apps
Add your mail program, finance software and the like under **Sensitive apps** in the tray menu: switch to the app, then choose **Add active app**. It works in camera and virtual monitor mode and only applies to following.

- **Checked** (default): the app is never shared, the last window stays.
- **Unchecked:** you are asked before the shared area switches to it. The question isn't visible to your audience. Your answer counts for all windows of the app, until you share another app.
- As long as such an app is active and you haven't agreed, the shared picture is frozen if one of its windows lies in the shared area.
- If you join meetings in the browser, add the browser too. A browser is always treated as a whole, single websites can't be added.

> **This is a safety net, not a guarantee.** The content can be visible for a fraction of a second before the tool reacts. Sensitive windows that aren't active, or sensitive content in other apps (e.g. a mail attachment opened in Excel), aren't detected. A fixed area or a window you lock yourself isn't protected.

### Different monitor setups
The areas are remembered per monitor setup (which monitors are connected, their arrangement and resolution). If you use your laptop with different docking stations, or with the lid closed, each setup keeps its own areas and they are restored when you connect to that setup again. On a new setup the tool keeps the last areas if they still lie on a monitor; otherwise it moves them to the primary monitor and asks you to set the area.

## Command Line Options / SnapToProcess
You can create a .bat file or use a desktop shortcut to add command line options to let the tool snap to a certain process on startup.
Use process name or better process ID (MainWindow process ID) to accomplish this.

-n => Process name (e.g. firefox)
-i => PID
--color => Background color: a named color, a hex code RRGGBB/AARRGGBB, or 'Transparent'.

Everything else is in the [tray menu](#tray-icon--modes).

Examples
```
ScreenshareHelper.exe -n notepad2
ScreenshareHelper.exe -i 12345
```
## Virtual camera
*Experimental, Windows 11, x64 package only.* In the **Virtual camera** mode (tray menu) the tool shows the capture area as a webcam called **ScreenshareHelper** (1920×1080, scaled with black bars, including the mouse pointer). Select it as camera in Teams, Zoom or the Windows Camera app. The camera exists while the tool is running in that mode. Use **Set area...** to choose the area.

The first time you use it (or via **Setup > Install virtual camera**), the tool offers a one-time setup: after confirming the Windows admin prompt it copies the camera component (`ScreenshareHelper.VirtualCamera.dll`) to `C:\Program Files\ScreenshareHelper\VirtualCamera` and registers it there. Windows' camera service loads it from that protected folder. After an update with a changed camera component, the tool offers to update it the same way.

To remove it: **Setup > Uninstall virtual camera**.

> Camera images are compressed more than screen sharing, so small text may be less sharp than when sharing the window.

## Virtual monitor
*Experimental.* Instead of sharing the tool's window, share a whole (virtual) screen: switch to the **Virtual monitor** mode in the tray menu, place the window over the area you want to show and click **Set**. The tool adds an extra monitor to Windows and shows that area on it, full screen (scaled to fit, black bars, including the mouse pointer). In Teams or Zoom, share that screen. The virtual monitor area is separate from the normal capture area. A thin red frame marks the shared area on your screen; it is click-through and not captured itself, and you can turn it off in the tray menu. Switching to another mode (or closing the tool) removes the monitor again.

The virtual monitor needs the free [Parsec Virtual Display Driver](https://support.parsec.app/hc/en-us/articles/360054478211-Parsec-Virtual-Displays) (signed, installed once with administrator rights). If it is missing, the tool offers to download and run the installer (also in **Setup** in the tray menu, where you can uninstall it again). You don't need a Parsec account or the Parsec app.

If the driver stops working (e.g. after a driver crash), the tool offers to restart it: in the middle of a session with a notification (click it) and a warning sign on the tray icon instead of a dialog, and any time with **Setup** > **Repair** in the tray menu. This needs administrator rights, so Windows asks for them unless the tool already runs as administrator.

The resolution drop-down sets the monitor resolution: **1920x1080** (default, what Teams shares at most), 1280x720, 2560x1440, 3840x2160 or **Auto** (the largest resolution that fits into the area without upscaling). If the area doesn't have the monitor's aspect ratio, the image gets black bars; **16:9** makes the window 16:9 (keeps the height, adjusts the width) before you click "Set".

The monitor is placed at the bottom-right corner of your desktop, touching the other monitors only at the corner, so your mouse can't wander onto it.

## Donate
If you like the tool, just [Paypal.me](https://paypal.me/mlproe?locale.x=de_DE)

## Contribute
Yes, I know: The tool is not perfect. So, any help is appreceated

## Screenshots
Well, it's a transparent window :-)

![picture 1](doc/images/83c92506bc6e1ba56337b0daabd84b3b98f0cc2f6c8e278105221f8662cce864.png)  
