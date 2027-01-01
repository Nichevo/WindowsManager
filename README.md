# Window Dock

A slim bar for a wide Windows screen. It keeps two main windows side by side, puts smaller popups in a side or top panel, and shows or hides each one with a click.

## Build

You need Windows 10 or 11 (64-bit). The compiler and .NET Framework 4.8 come with Windows, so there is nothing to install.

1. Quit Window Dock if it is running.
2. Run `source\build.cmd`. It writes `WindowDock.exe` next to the `source` folder.
3. Start `WindowDock.exe`. The first time, it lists your open windows so you can pick a slot for each.

## Slots

- **Left** and **Right** show one window at a time. Several apps can share a slot, and you can flick between them.
- The row of five small pictures at the start of the bar shares the screen between Left and Right: Left fills the screen, Left bigger, even, Right bigger, Right fills the screen. Click a full one again to put everything back.
- **Side** and **Top** are panels that can show several windows at once. Drag an edge to resize them, and drag buttons on the bar to change the order.
- **Hold** is not a place on the screen. Its windows wait out of sight, and open where they were when you click their name.

While Side or Top is switched off, its buttons are small and share a line. They still work: click one to show only that window. When the bar gets full, the names under the buttons go first, and only when one column no longer fits do the icons go two side by side, so that everything stays on the bar. They go back when there is room again.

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

- A red dot on a button means the app wants your attention: it flashed its window, the number in its title went up, as in "(3) Chat", or it sent the dock an alert (see the next section). Click the button to go to that window. Some apps have a small window in a panel and a main window of their own. The button of the small one then still only shows and hides it. To see what the alert is about, click the app's name at the end of the bar, which has a red dot too, or right-click the button.
- Point at a button to see a live picture of its window. For a terminal in Hold you see the last lines of its text. An app can also send views of its own to show there (see "Views from other apps").

## Numbers and alerts from other apps

Other programs can show numbers at the end of the bar, such as how busy the PC is, and raise the red dot. Point at a number for details and a graph of its past, click it to go to its app, and right-click it to choose which numbers show. The graph covers the last hour. For numbers that change slowly, choose 6 or 24 hours under "Graphs show" in the same menu, for each app. The dock remembers a day of each number, also when it is closed and started again.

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
| `pid` | The process that the app's windows belong to, so the red dot goes on its button. If several are docked, it goes on the main one rather than on one in a panel |
| `profile` | Instead of `pid`, for an app that is a browser window: its `--user-data-dir` folder |
| `title` | With `profile`, when more windows use that folder: the title of the page that is meant, without the " - [Guest]" that Edge may add. Its button in the dock then never takes another of them |
| `open` | Full path of a program or shortcut that brings up the app's window. A click on a number or an alert runs it, or goes to the docked window if there is no `open`. With `profile` it runs only when that window isn't open, and a click on its button in the dock runs it then too |
| `numbers` | `label` has room for 4 characters and `value` for 9. `name` and `detail` show when you point at it. `level` is "ok", "warn" (yellow) or "bad" (red), or for prices "up" (green) or "down" (red). `graph`, as in a view (see "Views from other apps"), is for an app that keeps the past itself. It then shows instead of what the dock remembers. `picture`, also as in a view, is a PNG to show in place of the graph |
| `alerts` | What the user hasn't dealt with yet, newest first. An alert keeps the same `id` for as long as it lasts |

All fields are optional. A program that writes such a file should:

- Write it again every few seconds, even if nothing changed. The numbers turn grey after 30 seconds without an update, and go after 5 minutes.
- Write to a temporary file and rename that, so the dock never reads half a file.
- Delete the file when it closes, unless it has tasks (see the next section).
- Leave out passwords and other secrets, as other programs can read the file too.

## Tasks from other apps

A to-do app can put its most important tasks in the same file. They show when you point at the app's button, instead of the picture of its window. Turn the mouse wheel to see the window. To have them always in view, right-click the button, choose "Keep in the side panel" and then "Tasks". That opens a small Tasks window, which you can move, hide and order like any other. In there, click a task to open it in its app, or click the ring in front of it to tick it off.

```json
{
  "app": "Some to-do app",
  "pid": 12345,
  "open": "C:\\path\\to\\app.exe",
  "openTask": "todoapp://open?id={id}",
  "doneTask": "todoapp://done?id={id}",
  "tasks": [
    {"id": "7", "title": "Water the plants", "due": "2026-03-04T15:00", "star": true, "note": "Home"}
  ],
  "more": 14
}
```

| Field | Means |
| --- | --- |
| `tasks` | At most 20, in the order to show them. `due` is a date, or a date and time without a time zone. `star` and `note` are optional |
| `more` | How many other open tasks the app has |
| `openTask` | What the dock starts `open` with when you click a task. `{id}` becomes the id of the task |
| `doneTask` | The same for ticking it off. Without it there are no rings |

In the side panel, tasks stay for a week when the app has closed, with the time the list is from. So such an app writes the file again once a minute while it runs, and doesn't delete it when it closes. `open` should not start a second copy of the app, but pass the link on to the one that is running.

## Views from other apps

A live picture of a whole window is often too small to read. So an app can send views that are made for the dock: a few lines of text, bars, a graph or a picture. Point at the app's button and turn the mouse wheel to go through them. The dock remembers which one you left it on. To keep one in sight, right-click the button, choose "Keep in the side panel" and pick it. The dock opens a small window for it, which you can move, hide and order like any other.

```json
{
  "app": "Some app",
  "pid": 12345,
  "views": [
    {
      "id": "rooms",
      "name": "Rooms, last 24 hours",
      "rows": [
        {"label": "Kitchen", "value": "21.4°C", "values": [20.9, 20.6, 20.8, 21.4]},
        {"label": "Fridge", "value": "9.2°C", "level": "bad"},
        {"label": "Heating", "value": "1.8 kW", "share": 0.72}
      ],
      "graph": {"values": [0.4, 0.5, null, 1.9, 2.5], "from": "yesterday", "to": "now"}
    },
    {"id": "plan", "name": "Floor plan", "picture": "someapp-plan.png"},
    {"id": "queue", "name": "The queue", "part": [0, 0.2, 0.5, 0.6]}
  ]
}
```

At most 8 views. Each has an `id` that never changes, a `name`, and one or more of these:

| Field | Means |
| --- | --- |
| `rows` | At most 14 lines with a `label` and a `value`, and `level` as for numbers. `share`, from 0 to 1, draws a bar. `values` draws a small line graph |
| `graph` | Up to 200 `values`, oldest first, with `null` for a gap. `from` and `to` are written under its ends |
| `picture` | A PNG in the same folder, with a name that starts with the name of the app's file. Beside a button it is shown at half its size |
| `part` | A part of the app's own window, shown live: left, top, width and height, each as a share of the inside of the window. It works only while the window is open |

An app without a window can send views too. They show when you point at its name on the bar.

## Less clutter

- Right-click a button and choose "Taskbar and Alt+Tab" to say where Windows itself lists that window: in both, in Alt+Tab only, or in neither. The menu does the same for every docked window. An icon that is pinned to the taskbar stays there until you unpin it.
- While a video or game fills the screen, the bar stays under it, also when you use another screen meanwhile.
- Apps that aren't open are tucked away. Click "2 not open" near the end of the bar to show or hide them. Each keeps its own icon, and one that has none shows its initials.
- A button is called after its app, not after what was open in it. Right-click it and choose "Rename..." to give it a name of your own.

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
- Settings are saved in `%APPDATA%\WindowDock`. They include window titles and program paths, so don't share or commit them. The version before the last change is kept beside them as `settings.json.last`, and the dock uses that one if the file can't be read. The folder `icons` there holds the icons of the apps in the dock.
- Faults that nobody expected go to `errors.log` in the same folder, which stays under 200 KB. The menu says so when there was one since the dock started.
- When you quit the dock, the popups it had hidden show again, so you can always reach them. When you start it again, it hides them again.
- To put a new version in place without that, rename the `WindowDock.exe` that is running, put the new one there and run `WindowDock.exe --replace`. It takes over from the copy that is running, and what was hidden stays hidden.
- If a program opens when you didn't expect it, look in `%APPDATA%\WindowDock\opened.txt`. It lists the last 100 things the dock opened, when, and which click did it. It also says when a hidden window showed itself. The dock hides such a window again at once.
- The dock makes no network connections.

## Your own switches and menu entries

Two optional files beside the settings, in `%APPDATA%\WindowDock`. The dock reads them when it starts.

`switches.json` puts up to three switches of things outside the dock on the bar. A switch is off while `File` has the text `OffWhen` in it. A click runs `Program` with `TurnOn` or `TurnOff`, a right-click offers `More` as well. With `Admin`, Windows asks first.

```json
[{ "Name": "GUARD", "Title": "My guard", "File": "guard.txt", "OffWhen": "paused", "Program": "guard.exe", "TurnOn": "on", "TurnOff": "off", "More": "Settings...", "MoreWith": "settings", "Admin": true, "OffText": "Paused" }]
```

`File` and `Program` are full paths.

`menu.json` adds entries to the dock's menu that start what an app gives as `open` in its feed, with something added. `App` is the name of its feed file, and `From` the first version of the program that knows it: with an older one the entry doesn't show. With `"Numbers": true` a click on one of its numbers on the bar does the same, while its name still opens the app.

```json
[{ "Text": "Quick view", "App": "meter", "With": "--quick", "From": "1.2.0" }]
```
