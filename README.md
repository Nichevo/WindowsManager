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
- **Hold** is not a place on the screen. Its windows wait out of sight, and open where they were when you click their name.

## Add a window

- Click **+** on the bar, then click a window. The slot it will go to is shown beside its name, and the arrow beside it lets you choose another.
- Or drag the window onto the bar and drop it in the section you want.
- An app goes back to its slot when you open it again, even if you have installed it in another folder since.
- Windows you remove from the dock are remembered with their name and slot. If they are closed, they are listed under "In the dock before", and a click brings them back.

Hold Shift while you drag a window to drop it into the slot under the mouse. Right-click a button on the bar for more choices, or click the menu button for settings.

## Terminals in Hold

Hold is meant for windows that should keep running without being in the way, such as terminals. A terminal goes there when you minimise it (you can turn that off by right-clicking HOLD). Click its name to open it, and click again or minimise it to put it away.

When you close a terminal that was in Hold and open it again, it goes back there. It stays on the screen while you are in it, and goes out of sight when you turn to another window. The dock knows it by the command it was started with, such as a script, or by its title. It saves a code for that command, not the command itself. One plain shell is like any other, so those only go to Hold when you minimise them. If you don't want a terminal to go back, right-click its name and choose "Remove from dock".

The mark in front of the name shows how it is doing:

| Mark | Means |
| --- | --- |
| Green dot | A program is running in it, or working |
| Green ring | No program is running in it, or the program is waiting for you |
| Yellow dot | Not responding |
| Red cross | It closed while it was out of sight. Click it to clear it, or open the terminal again |

A red dot appears beside the name when the program stops or starts waiting for you while the terminal is out of sight. The dock can only tell that a program is waiting if it shows a spinner in the title while it works, as Claude Code does.

## Alerts and previews

- A red dot on a button means the app wants your attention: it flashed its window, the number in its title went up, as in "(3) Chat", or it sent the dock an alert (see the next section). Click the button to go to that window.
- Point at a button to see a live picture of its window. For a terminal in Hold you see the last lines of its text.

## Numbers and alerts from other apps

Other programs can show numbers at the end of the bar, such as how busy the PC is, and raise the red dot. Point at a number for details and a graph of its last hour, click it to go to its app, and right-click it to choose which numbers show.

The dock measures nothing itself. It shows what each program keeps in a small file of its own, `%LOCALAPPDATA%\WindowDock\feeds\<name>.json`:

```json
{
  "app": "Some app",
  "pid": 12345,
  "open": "C:\\path\\to\\app.exe",
  "numbers": [
    {"label": "CPU", "name": "Processor", "value": "28%", "level": "ok", "detail": "backup.exe 12%"}
  ],
  "alerts": [
    {"id": "42", "title": "Backup failed", "detail": "The disk is full."}
  ]
}
```

| Field | Means |
| --- | --- |
| `app` | The name shown above the numbers |
| `pid` | The process that the app's windows belong to, so the red dot goes on its button |
| `profile` | Instead of `pid`, for an app that is a browser window: its `--user-data-dir` folder |
| `open` | Full path of a program or shortcut that brings up the app's window. A click on a number or an alert runs it, or goes to the docked window if there is no `open`. With `profile` it runs only when that window isn't open |
| `numbers` | `label` has room for 4 characters and `value` for 9. `name` and `detail` show when you point at it. `level` is "ok", "warn" (yellow) or "bad" (red), or for prices "up" (green) or "down" (red) |
| `alerts` | What the user hasn't dealt with yet, newest first. An alert keeps the same `id` for as long as it lasts |

All fields are optional. A program that writes such a file should:

- Write it again every few seconds, even if nothing changed. The numbers turn grey after 30 seconds without an update, and go after 5 minutes.
- Write to a temporary file and rename that, so the dock never reads half a file.
- Delete the file when it closes.
- Leave out passwords and other secrets, as other programs can read the file too.

## Less clutter

- Right-click a button and choose "Keep off Windows' taskbar" to take that window's button off the taskbar, or use the menu to do it for every docked window. Alt+Tab still finds the window. An icon that is pinned to the taskbar stays there until you unpin it.
- Apps that aren't open are tucked away. Click "2 not open" near the end of the bar to show or hide them.

## Keyboard shortcuts

All of these use Ctrl+Alt.

| Key | Does |
| --- | --- |
| 1 to 9 | Show or hide a window in the Side or Top panel |
| D | Open or close the Side panel |
| T | Open or close the Top panel |
| Left, Right, Down, Up | Send the current window to Left, Right, Side or Top |
| H | Put the current window in Hold |
| ` | Flick to the next window that shares the slot |
| B | Give the current side more room, or even them up |
| F | Fill the screen with the current side, or put it back |

## Good to know

- Windows in Hold are hidden from the taskbar and from Alt+Tab. When you quit the dock, it puts them back on the taskbar. If it was ended by force, start it again to get them back.
- Windows won't let the dock move apps that run as administrator, such as Task Manager. Choose "Restart as administrator" in the menu if you want to dock those.
- Settings are saved in `%APPDATA%\WindowDock`. They include window titles and program paths, so don't share or commit them.
- The dock makes no network connections.
