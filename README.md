# Window Dock

A slim bar for a wide Windows screen. It keeps two main windows side by side, puts smaller popups in a side or top panel, and shows or hides each one with a click.

## Build

You need Windows 10 or 11 (64-bit). The compiler and .NET Framework 4.8 come with Windows, so there is nothing to install.

1. Quit Window Dock if it is running.
2. Run `source\build.cmd`. It writes `WindowDock.exe` next to the `source` folder.
3. Start `WindowDock.exe`. The first time, it lists your open windows so you can pick a slot for each.

## Slots

- **Left** and **Right** show one window at a time. Several apps can share a slot, and you can flick between them.
- **Side** and **Top** are panels that can show several windows at once. Drag an edge to resize them, and drag buttons on the bar to change the order.

Hold Shift while you drag a window to drop it into the slot under the mouse. Right-click a button on the bar for more choices, or click the menu button for settings.

## Keyboard shortcuts

All of these use Ctrl+Alt.

| Key | Does |
| --- | --- |
| 1 to 9 | Show or hide a window in the Side or Top panel |
| D | Open or close the Side panel |
| T | Open or close the Top panel |
| Left, Right, Down, Up | Send the current window to Left, Right, Side or Top |
| ` | Flick to the next window that shares the slot |
| B | Give the current side more room, or even them up |
| F | Fill the screen with the current side, or put it back |

## Good to know

- Windows won't let the dock move apps that run as administrator, such as Task Manager. Choose "Restart as administrator" in the menu if you want to dock those.
- Settings are saved in `%APPDATA%\WindowDock`. They include window titles and program paths, so don't share or commit them.
- The dock makes no network connections.
