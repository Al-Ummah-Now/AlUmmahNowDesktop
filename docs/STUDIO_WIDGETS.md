# Studio's desktop widgets (Windows)

Live pieces of a channel's numbers on the desktop, behind the other windows. They are Studio's own windows, not cards on the
Windows 11 Widgets board (a board provider would need the MSIX package, and is not built). Linux Studio has the same shared code
but no page: a Wayland desktop gives an app no place behind other windows, so nothing is offered there.

| Widget | Sizes | Source (all existing endpoints) | Large adds |
|---|---|---|---|
| Channel overview | S M L | `GET /api/analytics/channels/:id` | six figures with their change |
| Views | S M L | the same | the previous period over the days, best day, average, all time |
| Subscribers | S M | the same | |
| Watch time | S M | the same | |
| Audience | M L | the same (traffic, countries, devices) | countries and devices |
| Top videos | M L | `GET /api/channels/:id/analytics/top-content` | six in place of three, with the average view |
| Latest video | M L | `GET /api/channels/:id/content`, then `GET /api/analytics/videos/:id` | its views each day, watch time, average view |
| Live now | S M | `GET /api/live-streams`, and `GET /api/live-streams/:id/state` while on air | |

The figures equal the Analytics page: the same requests, the same days and the same formatters. Left out: the latest video
compared with the channel's usual, because the server has only lifetime totals of older videos, which would not be a fair measure.
A private video or stream is named "Private video" or "Private stream", with no title or picture.

## Several channels

The channel and the period belong to each widget, so one kind can be on the desktop many times: Views of one channel beside
Views of another, or 7 days beside 28. A widget either has a channel or follows "The one open in Studio". Both are in its own
menu and on the Widgets page. With several channels every widget shows its channel's name and logo (its initials without one)
and says it to a screen reader. With one channel nothing is asked and the name stays out. A press opens Studio at that channel.

"Add a set" on the page adds several widgets for a channel, laid out together:

| Set | Widgets |
|---|---|
| Essential | Channel overview, Latest video, Subscribers, Live now |
| Analytics | Views, Subscribers, Watch time, Top videos, Audience |
| Everything | all eight |

A set adds only the kinds that channel does not have yet, and only what the person may see there. What is on the desktop is not
moved, resized or changed.

Widgets never lie over each other. When the chosen screen is full, a set's widgets come smaller, then go to another screen; one that still
has no room stays in the list, marked as waiting, and shows when there is room. The first column of desktop icons is left free. A widget dropped on another goes to the nearest
free place.

**Desktops from before.** The saved file had one channel for each account and one period for the whole desktop. When it is read,
every widget keeps its place and size and gets that channel and that period.

**Another account.** A widget tied to a channel of the first account follows the open channel for the second one. When that would
only repeat a widget that is there already, it is not shown until its own account is back. Signing out drops the account's channels,
and the widgets that would only repeat.

## Which screen

With more than one monitor the page has "Screen" above the sets: a picture of the monitors as they stand (never mirrored), the
same as a list, and "Show numbers on screens", which puts a large number on each for three seconds. "Main screen", the default,
follows whichever is the main one in Windows. A choice moves all the widgets there in the arrangement they have, as far as it
fits, and new ones, sets and "Arrange them again" use it. The tray menu has the same choice. In a widget's own menu "Move to
screen" is for that widget, and "Move this channel's widgets to screen" for its channel; neither changes the choice. "Lock their
places" is about dragging only.

- **Numbers** go from left to right, then from top to bottom. Windows Settings has its own, which no program can read.
- **Which monitor is which** is saved as the device interface path (`EnumDisplayDevices`), which stays when a monitor is unplugged
  and comes back or when others come and go. Files from before have `\\.\DISPLAY1`; they get the path once that monitor is there.
- **An unplugged monitor**: its widgets are on the main screen for now, never over those that belong there, and nothing of it is
  saved. When it is back, each returns to its own place. The page says so while there are still two or more monitors.
- **No room**: widgets that do not fit stand on another screen, or wait, and the page says how many. A widget sent to a full
  screen from a menu stays where it was, and the tray icon says so.

The monitors are read again when Windows tells of a change (and once more a moment later, as Windows moves windows itself then),
after sleep, every 30 seconds, and every 2 seconds while the page is open.

## Where the code is

- `src/AlUmmahNow.Studio/Widgets`: what is on the desktop (`WidgetBoard`), one shared fetch for all of them (`WidgetFeed`,
  `WidgetPace`), what each says (`WidgetFaces`), and the whole for an app (`WidgetCenter`). No UI framework.
- `src/AlUmmahNow.Studio.Widgets`: draws a face with Skia, the app's fonts and its own bidirectional text. `WidgetPattern` is the ornament
  behind it: eight-pointed stars and interlaced bands, made once per size and quieter behind words.
- `src/AlUmmahNow.Studio.Windows/Widgets`: the layered windows, the tray icon, one owner among several copies of Studio, start
  with Windows. `WidgetsPage.cs` is the page.

## How often they update

One setting for all widgets, in Settings and on the Widgets page: near real time, every 5, 15 (the default) or 30 minutes, every
hour, or only when refreshed. A widget always shows when its numbers are from.

Near real time reads what changes fast once a minute (the period's figures, the latest video, a stream on air), the newest video
and the streams every 5 minutes, the top videos every 15. A channel with more than 200 videos has its period read every
5 minutes, because the server reads each of its videos for that answer. Only what the widgets on the desktop need is asked for.

Widgets of the same channel share its requests, and those with the same period share the period's. A channel no widget shows is
not asked for. At most two requests per channel and six in all run at once, and the timer starts at most six every 5 seconds, the
oldest first. One channel that fails, is removed or is no longer allowed changes only its own widgets; when the server says "too
many requests", all of them wait.

Requests an hour with all eight widgets for each channel, one period and a stream on air on each (`WidgetFeedTests` counts them):

| Channels | Near real time | Every 15 minutes |
|---|---|---|
| 1 | 208 | 24 |
| 3 | 624 | 72 |
| 8 | 1,664 | 192 |

A second period on the same channel adds that period's figures and its top videos.

Nothing is asked for while the computer is locked or asleep, the screen is off or the widgets are hidden. Failures wait longer
each time, whatever the setting; a refresh by hand always works.

## Privacy

The figures are in memory only. After a restart the widgets load again. `%LOCALAPPDATA%\AlUmmahNowStudio\widgets.json` has which
widgets, where, and each one's period and channel id; no figures, titles or tokens. Signing out or switching the account clears
the figures of every channel at once. Only the running Studio uses the session: a second start while the widgets are up brings
that Studio forward and ends. Logs have kinds of failure, never figures or titles.

## The window, quitting and updates

- With widgets on the desktop, closing Studio's window leaves the app in the tray (it says so once). Without widgets it ends, as before.
- "Quit Studio" in the tray menu ends it. A running broadcast is asked about first, as at the close button.
- An update that waits for Studio to close still gets that: closing ends the app, it is updated, and the widgets come back without the window.
- "Start with Windows" is a value under the user's `Run` key with `--widgets`. The per-user setup removes it when Studio is
  removed. The MSI cannot, so the entry may stay; Windows skips it. The MSIX package does not offer the switch.

## Checking it

`dotnet test tests/AlUmmahNow.Studio.Tests --filter "FullyQualifiedName~Widgets"`, with `AUN_WIDGET_FRAMES=<folder>` to write every widget, size and state
as pictures. `.github/workflows/studio-widgets-windows.yml` puts them on a real desktop at 2560 × 1440 and checks how they behave.
Demo switches: `AUN_DEMO_WIDGET_BOARD=<file>` (what is on the desktop; a demo never touches the real file),
`AUN_DEMO_WIDGET_SCREENS` (`two`, `three`, or a file with a line `id|name|x|y|width|height|scale|main` for each monitor, read again as
it changes), `AUN_DEMO_WIDGET_CHANNELS=1` (three channels with different figures), and `AUN_DEMO_WIDGET_STATE` (`onair`, `loading`, `signedout`, `gone`, `noaccess`, `offline`, `old`).
