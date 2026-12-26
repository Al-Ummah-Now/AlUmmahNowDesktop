# AlUmmahNowDesktop

تطبيقات الأمة الآن الأصلية للحاسوب وتلفزيونات Samsung، مكتوبة بـ C#/.NET: تطبيق المشاهدة وتطبيق الاستوديو لويندوز (WinUI 3) ولينكس (GTK 4)، وحزمة Tizen للتلفزيون. البناءات المنشورة حتى الآن تجريبية وغير موقّعة.

Al Ummah Now's native desktop and TV apps in C#: the viewer and Studio for Windows (WinUI 3) and Linux (GTK 4 / libadwaita), a Samsung Tizen TV package, and a staff-only Admin app for Windows. The viewer and Studio share one application layer and get their API, sign-in, upload and media logic from [AlUmmahNowCore](https://github.com/Al-Ummah-Now/AlUmmahNowCore).

- Site: [www.alummahnow.net](https://www.alummahnow.net) · Developer site: [alummahnow.dev](https://alummahnow.dev)
- Plan: [`docs/PLAN.md`](docs/PLAN.md) · Releases and stores: [`docs/RELEASE.md`](docs/RELEASE.md) · Admin app: [`docs/ADMIN_WINDOWS.md`](docs/ADMIN_WINDOWS.md)

## What it builds

| App | Windows x64 | Linux x86-64 | Samsung TV (Tizen) |
|---|---|---|---|
| **Al Ummah Now** (viewer) | WinUI 3, `Windows.Media.Playback`, System Media Transport Controls | GTK 4 and libadwaita through Gir.Core, GStreamer, MPRIS | NUI, 10-foot UI, `Tizen.Multimedia.Player` |
| **Al Ummah Now Studio** (creators) | WinUI 3, Media Foundation | GTK 4, GStreamer | — |
| **Al Ummah Now Admin** (staff only) | WinUI 3 | — | — |

- Windows needs Windows 10 (19041) or Windows 11, x64. Linux packages target x86-64 distributions with libadwaita 1.5: Studio's `.deb` Ubuntu 24.04+, the viewer's Ubuntu 26.04+ or Debian 13+ (its video sink, `gstreamer1.0-gtk4`, is not in 24.04); the Flatpak bundles run anywhere.
- The Tizen viewer compiles and packages in CI but has not run on a TV or an emulator yet. Its package is signed with the Tizen SDK's test certificate, for developer TVs.
- The Admin app is internal. It is never published to GitHub Releases or as a workflow artifact.

## Downloads

Get builds from the [releases page](https://github.com/Al-Ummah-Now/AlUmmahNowDesktop/releases). Routine releases are full releases (`v0.1.0` and on); `-preview.N` tags are builds someone wants tested first. **Every package is unsigned** for now: Windows SmartScreen shows "Windows protected your PC" (choose *More info*, then *Run anyway*), and the MSI installer asks for administrator rights. Check files against `SHA256SUMS.txt` in the release.

| Platform | Viewer | Studio |
|---|---|---|
| Windows 10/11 x64 | `AlUmmahNow-Windows-<v>-x64-unsigned.msi`, `-portable-unsigned.zip` | `AlUmmahNow-Studio-Windows-<v>-x64-unsigned.msi`, `-portable-unsigned.zip` |
| Ubuntu/Debian x86-64 | `alummahnow_<v>_amd64.deb` | `alummahnow-studio_<v>_amd64.deb` |
| Any Linux with Flatpak | `AlUmmahNow-Linux-<v>-x86_64.flatpak` | `AlUmmahNow-Studio-Linux-<v>-x86_64.flatpak` |
| Samsung TV (Tizen) | `AlUmmahNow-Tizen-<v>-unsigned.tpk` | — |

Every release, preview or full, connects to production. Local, dev and CI builds connect to QA; the environment variable `AUN_ENV=qa` or `AUN_ENV=prod` picks one in any build. Signed builds follow once the project has a code-signing certificate; the release workflow attaches signed MSIX files when the certificate secrets exist.

## Features

**Viewer (Windows, Linux)**

- Home with rails of videos, in English and Arabic with right-to-left layout, light and dark themes, and the system's high-contrast colours.
- Watch page: HLS playback, quality selection, playback speed, skip forward and back, WebVTT subtitle tracks rendered identically on every platform, with the reciter credit on Quran captions; share a short link, optionally at the current time.
- Live: a list of live and upcoming streams, premieres with a countdown, the recording after a stream ends, the chat beside the stream, and a reminder before a stream starts (signed in).
- Notifications inbox with an unread badge and mark-all-read, quiet hours, and an events calendar with a type filter. Quiet hours and the calendar follow the server's feature switches.
- Sign in through the browser with several accounts, and switch, add or sign out of them in the account menu. When a session ends, the app first asks the browser to sign the same person in again without a form; signing out the last account signs the browser out too. Settings for language, theme, app updates and diagnostics (consent-gated crash and performance reports through Core).
- App updates: a bar or a screen when a new version is out, a forced screen when the server sets a minimum version, and Settings → Updates with "Install updates automatically". The per-user Windows setup updates itself (Velopack) after checking the signed manifest with Core; the MSI, the zip, a downloaded MSIX and the Linux packages open the releases page instead. All of it is behind the server's `appUpdates` switch.
- System media controls: SMTC on Windows, MPRIS on Linux. Screen readers through UI Automation and AT-SPI.

**Tizen TV viewer**: a 10-foot app built from the shared layer, with the Tizen player. Packaged only; see the note above.

**Studio (Windows, Linux)**

- Sign in through the browser with several accounts, pick a channel among the ones you can upload to, and switch between people and channels from the identity menu. On Windows, sign in with a passkey and add a passkey (WebAuthn).
- Upload one video, many or a whole folder, with values set for all: title pattern (`{filename}`, `{n}`, `{date}`), description, category, language, visibility, playlists, tags and a staggered schedule. Uploads are resumable through Core and continue after a restart; a watched folder picks up new files.
- Files named after a video are read with it, as the Tools bulk importer reads them: captions (`name.ar.srt`, `name.en.vtt`, `.sbv`), chapters (`name.chapters.txt` or `.json`), a thumbnail (`name.jpg`, `name.thumb.jpg`, `name.cover.jpg` or `.thumbs/name.jpg`), yt-dlp's `name.info.json`, a folder's `metadata.csv` and a video's own `name.json`. A title or description given without its language goes into the Arabic or the English field by the letters it is written in; one given as Arabic or English stays there. yt-dlp's `name.description` is used only when no other file has a description. Each value a file gives replaces the "Set for all" one, and the upload list shows what was found before anything is uploaded. A caption named without a language takes Arabic or English from its text when it can tell; otherwise you choose Arabic, English or leave it out. Captions are added once the video exists, chapters once it is processed.
- A file this account already uploaded to the channel from this computer is shown as uploaded and left out; you can upload it again. A file whose upload never finished goes on in the same video. The check uses the server's upload fingerprint (name, size, last change and a hash of the first and last MiB) and asks the server whether that video is finished, unfinished or gone.
- Transcription on this computer, as a step of the batch: each uploaded video's speech is turned into text with on-device whisper (pick a model, downloaded on first use) and sent as the Arabic or English caption draft. A file with its own caption files keeps them instead. When chosen, the server then translates the captions into the other language as drafts, from the plan's caption minutes; running out is said, and the video stays as it is. The upload never waits for any of it.
- Settings → Upload speed: how many files are checked, pre-encoded and uploaded at once, with the Tools importer's limits (8, 4 and 5). The defaults keep what Studio did before: 2 checks and 3 uploads; pre-encode, which had no limit, starts at its cap of 4. Transcription runs one video at a time.
- Videos: live search over your catalog, edit one video, bulk edit, delete, and Recently deleted with restore.
- Analytics: a daily chart and a table for the channel, hidden when the account's tier has analytics off. The Upload tab and bulk schedule follow the tier's features the same way.
- Desktop widgets (Windows): views, subscribers, watch time, the latest and the top videos, the audience and the live stream as live pieces on the desktop, in up to three sizes, each for a channel of its own. How often they update is in Settings, from near real time to only when refreshed. See [docs/STUDIO_WIDGETS.md](docs/STUDIO_WIDGETS.md).
- Timeline and encode: an editor timeline and an encode queue that produce H.264, with Media Foundation (hardware or software) on Windows and GStreamer on Linux.
- Updates, diagnostics, high contrast and screen readers, as in the viewer.

**Admin for Windows** (staff only): the video review queue in a native window, with browser sign-in, Windows Hello on open, approve, reject, request changes and escalate with undo, and media that is streamed and never written to disk. Distribution is a private channel; see `docs/ADMIN_WINDOWS.md`.

## Build, run and test

Needs the .NET 9 SDK (`global.json`) and, for the shared layer, the pinned `AlUmmahNow.Core` package, which `scripts/fetch-core.sh` downloads from its public release into `.nuget-local` and checks by SHA-256. Linux builds need GTK 4, libadwaita and GStreamer installed (the CI workflows list the exact packages). WinUI and Tizen builds need Windows and the Tizen workload, so use CI for those.

The commands CI runs (`.github/workflows/ci*.yml`):

```sh
./scripts/fetch-core.sh

# shared layer, every push
dotnet build src/AlUmmahNow.CoreBridge -c Release
dotnet build src/AlUmmahNow.App -c Release
dotnet test tests/AlUmmahNow.App.Tests -c Release
dotnet test tests/AlUmmahNow.Studio.Tests -c Release
dotnet test tests/AlUmmahNow.Platform.Windows.Tests -c Release
AUN_FULL_DISK_SCAN=1 dotnet test tests/AlUmmahNow.Admin.Tests -c Release   # the media-never-on-disk test scans the disk
# against a real keyring (gnome-keyring and libsecret installed)
AUN_KEYRING_TEST=1 dbus-run-session -- bash -c 'echo -n ci | gnome-keyring-daemon --unlock --components=secrets >/dev/null; dotnet test tests/AlUmmahNow.CoreBridge.Native.Tests -c Release'

# viewer, Windows / Linux
dotnet build src/AlUmmahNow.Windows -c Release -p:Platform=x64
dotnet build src/AlUmmahNow.Linux -c Release

# Studio, Windows / Linux
dotnet build src/AlUmmahNow.Studio.Windows -c Release -p:Platform=x64
dotnet build src/AlUmmahNow.Studio.Linux -c Release

# Tizen package (.tpk) and the Admin app
dotnet build src/AlUmmahNow.Tizen -c Release
dotnet build src/AlUmmahNow.Admin.Windows -c Release -p:Platform=x64
```

Run a build of your own (any build that is not a release) with `AUN_DEMO=1` to use the fixture catalog and canned Studio accounts instead of any server. These demo and automation hooks (`AUN_DEMO`, `AUN_AUTOMATION`, `AUN_SCENE` and the rest, all read in `src/AlUmmahNow.App/Demo/DemoHooks.cs`) exist behind the `DEMO_HOOKS` build constant, which every build has unless `release.yml` passed `AunProd`; `scripts/no-test-hooks.mjs` fails a release that carries one, and `-p:DemoHooks=false` builds without them. The only variable a release reads is `AUN_ENV`. CI drives the real windows with `scripts/windows-scenario.ps1`, `scripts/windows-studio-scenario.ps1`, `scripts/linux-scenario.sh` and `scripts/studio-scenario.sh` under Xvfb or the runner's desktop, in English and Arabic, and fails on a crash or a wrong frame. Logs: `%LOCALAPPDATA%\AlUmmahNowStudio\logs` and `%LOCALAPPDATA%\AlUmmahNow\logs` (the viewer) on Windows, each with `crash.log` when an app crashed, `~/.local/state/alummahnow-studio/logs` on Linux.

## Layout

```
src/
  AlUmmahNow.CoreBridge/          C# interfaces in front of every aun-core call (netstandard2.0, net9.0)
  AlUmmahNow.CoreBridge.Native/   the Rust core runtime, telemetry, update checks, self-update (Velopack), update keys
  AlUmmahNow.App/                 shared viewer layer: view-models, live, HLS and WebVTT parsing, updates, i18n (en, ar)
  AlUmmahNow.Windows/             viewer, WinUI 3
  AlUmmahNow.Linux/               viewer, GTK 4 (Gir.Core) + GStreamer + MPRIS
  AlUmmahNow.Tizen/               viewer, Tizen TV (tizen50)
  AlUmmahNow.Studio/              shared Studio layer: upload queue and folder watch, videos, analytics, encode, timeline
  AlUmmahNow.Studio.Widgets/      draws the desktop widgets (Skia)
  AlUmmahNow.Studio.Windows/      Studio, WinUI 3 + Media Foundation
  AlUmmahNow.Studio.Linux/        Studio, GTK 4 + GStreamer
  AlUmmahNow.Platform.Windows/    Windows-only services (passkeys with webauthn.dll)
  AlUmmahNow.Platform.Linux/      Linux-only services
  AlUmmahNow.Admin/, Admin.Windows/   the staff review app
  Shared/WinUI, Shared/Gtk        update views, high contrast, Velopack installer
tests/                            xUnit suites for the shared layers, Admin, Windows platform and the native bridge
packaging/                        WiX (app.wxs), Flatpak manifests, release notes (en, ar)
store/microsoft/                  Store listings (viewer, studio; en-us, ar-sa), privacy and age-rating answers
scripts/                          fetch-core, scenarios, deb/flatpak packaging, release notes and manifest tools
spikes/                           throwaway validation (D9)
```

One build per brand: names, hosts and IDs come from `brands/`, never from code. See [docs/BRANDS.md](docs/BRANDS.md).

## Releases

Releases come only from `.github/workflows/release.yml`, from a tag on `main`. Nothing is uploaded by hand.

- `v1.2.3` is a full release, the routine kind: the daily repo check pushes the next one (patch bumped, named by the **Daily release** workflow) with `gh api …/git/refs` whenever main is new and green, and `release.yml` publishes it at once as the **Latest** GitHub release, its signed `app-release.json` on the stable update channel.
- `v1.2.3-preview.N` is a pre-release, pushed by hand only, for a build someone wants tested first: the workflow publishes a GitHub **pre-release** at once.
- Both build production packages (`-p:AunProd=true`). QA is the default only for local, dev and CI builds and dry runs.
- A pull request that changes packaging, or a manual run, is a dry run: the same builds and install checks, nothing released.

What the workflow does, in order:

1. `verify`: the tag is on `main`; the shared layers build and test.
2. `windows`: portable zip, MSI (WiX 5), a per-user setup with its update package (Velopack), and MSIX for the viewer and Studio. Each exe must carry a per-monitor DPI-aware manifest (`app.manifest`, checked by `scripts/check-dpi-manifest.ps1`). Studio's MSI and setup are installed, launched in demo mode and removed on the runner.
3. `linux`: self-contained publish, `.deb` and a Flatpak bundle for the viewer and Studio; Studio's `.deb` is installed and launched.
4. `tizen`: the TPK.
5. `msstore`: a draft Partner Center submission with the listing files in `store/microsoft/`, when the Store secrets and variables exist.
6. `manifest` and `sign`: `app-release.json` with every file's size and SHA-256, signed with the update-signing key. A tag without that key fails before anything is released.
7. `release`: the Latest release (or the pre-release) with every package, the signed manifest and `SHA256SUMS.txt`.

No step fails because an owner value is missing: it is skipped with a notice and the run stays green. Signed MSIX (code-signing certificate), Microsoft Store uploads and Samsung-signed TPKs each wait for the owner inputs listed in `docs/OWNER_INPUTS.md`. Until then, every package is unsigned.

The Admin app has its own workflow, `release-admin-windows.yml`, from an `admin-windows-vX.Y.Z` tag, which signs an MSIX and uploads it to a private channel. Nothing about it goes to GitHub Releases.

## Connections

- **[AlUmmahNowCore](https://github.com/Al-Ummah-Now/AlUmmahNowCore)**: the Rust core (API client, auth, TUS uploads, telemetry, update checks), consumed as the `AlUmmahNow.Core` NuGet package. Every call goes through `AlUmmahNow.CoreBridge`.
- **AlUmmahNow** (api-videos): the catalog, live, TUS upload and app-config endpoints, and the admin API the Admin app reviews from.
- **AlUmmahNowAuth**: the OAuth 2 + PKCE issuer the viewer, Studio and Admin sign in against, in the system browser.
- **AlUmmahNowApple** and **AlUmmahNowAndroid**: the sibling native apps with the same shared behaviour, specified in `docs/PLAN.md` from the platform spec in the AlUmmahNow monorepo.

## Licence

There is no licence file in the repository, so the code is not licensed for reuse. Security reports go through GitHub's private vulnerability reporting; see [`SECURITY.md`](SECURITY.md).

## Links

- Al Ummah Now: [www.alummahnow.net](https://www.alummahnow.net) and [videos.alummahnow.net](https://videos.alummahnow.net)
- How it is built: [alummahnow.dev](https://alummahnow.dev)
- Documentation for every repository: [AlUmmahNowWiki](https://github.com/Al-Ummah-Now/AlUmmahNowWiki)
