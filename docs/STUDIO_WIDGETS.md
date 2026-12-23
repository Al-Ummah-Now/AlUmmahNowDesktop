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

## Where the code is

- `src/AlUmmahNow.Studio/Widgets`: what is on the desktop (`WidgetBoard`), one shared fetch for all of them (`WidgetFeed`,
  `WidgetPace`), what each says (`WidgetFaces`), and the whole for an app (`WidgetCenter`). No UI framework.
- `src/AlUmmahNow.Studio.Widgets`: draws a face with Skia, the app's fonts and its own bidirectional text.
- `src/AlUmmahNow.Studio.Windows/Widgets`: the layered windows, the tray icon, one owner among several copies of Studio, start
  with Windows. `WidgetsPage.cs` is the page.

## How often they update

One setting for all widgets, in Settings and on the Widgets page: near real time, every 5, 15 (the default) or 30 minutes, every
hour, or only when refreshed. A widget always shows when its numbers are from.

Near real time reads what changes fast once a minute (the period's figures, the latest video, a stream on air), the newest video
and the streams every 5 minutes, the top videos every 15. A channel with more than 200 videos has its period read every
5 minutes, because the server reads each of its videos for that answer. Only what the widgets on the desktop need is asked for.

Nothing is asked for while the computer is locked or asleep, the screen is off or the widgets are hidden. Failures wait longer
each time, whatever the setting; a refresh by hand always works.

## Privacy

The figures are in memory only. After a restart the widgets load again. `%LOCALAPPDATA%\AlUmmahNowStudio\widgets.json` has which
widgets, where, and the chosen channel's id for each account; no figures, titles or tokens. Signing out or switching the account
clears every widget at once and drops the channel that account had chosen. Only the running Studio uses the session: a second start while the widgets
are up brings that Studio forward and ends. Logs have kinds of failure, never figures or titles.

## The window, quitting and updates

- With widgets on the desktop, closing Studio's window leaves the app in the tray (it says so once). Without widgets it ends, as before.
- "Quit Studio" in the tray menu ends it. A running broadcast is asked about first, as at the close button.
- An update that waits for Studio to close still gets that: closing ends the app, it is updated, and the widgets come back without the window.
- "Start with Windows" is a value under the user's `Run` key with `--widgets`. The per-user setup removes it when Studio is
  removed. The MSI cannot, so the entry may stay; Windows skips it. The MSIX package does not offer the switch.

## Checking it

`dotnet test tests/AlUmmahNow.Studio.Tests --filter "FullyQualifiedName~Widgets"`, with `AUN_WIDGET_FRAMES=<folder>` to write every widget, size and state
as pictures. `.github/workflows/studio-widgets-windows.yml` puts them on a real desktop at 2560 × 1440 and checks how they behave.
Demo switches: `AUN_DEMO_WIDGET_BOARD=<file>` (what is on the desktop; a demo never touches the real file) and
`AUN_DEMO_WIDGET_STATE` (`onair`, `loading`, `signedout`, `gone`, `noaccess`, `offline`, `old`).
