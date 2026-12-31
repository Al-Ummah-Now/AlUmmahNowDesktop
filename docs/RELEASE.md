# Release and store infrastructure

**Rule:** releases are built and uploaded **only by CI** (`.github/workflows/release.yml`) from a `v1.2.3` tag
(full release) or `v1.2.3-preview.N` (pre-release) on `main`. **Every tag, preview or full, builds production
packages** (`-p:AunProd=true`): they are the public downloads our sites link to. Only local, dev and CI builds (and
release dry runs) default to QA; `AUN_ENV=qa` picks QA in any build.

Routine releases are **full releases** (`v1.2.3`), pointing at production: unsigned does not mean preview. The
daily repo check pushes the next one (patch bumped, named by the [Daily release](#daily-release) workflow) whenever
main is new and green, and a full tag is
**published at once as the Latest GitHub release**, no draft: every file is checked against the signed
`app-release.json` (channel `stable`) before it goes up. Installed builds on the stable channel are offered it, and a
preview install's beta channel takes the newer of beta and stable. A pre-release tag (`-preview.N`) is pushed by hand
only, for a build someone explicitly wants tested first.

Never upload to a store by hand; the one exception is the very first Microsoft Store submission, which Partner Center requires to be
made in its web UI (step 2.4 below).

## What's new

Describe what people will notice in the pull request body. For example,

```text
Release note: Studio now checks free space before preparing a video.
Release note (ar): يتحقق الاستوديو الآن من المساحة الفارغة قبل تجهيز المرئي.
Release note apps: studio
```

When the apps need different notes, write several, one after the other, each with its own apps line after it.

For internal changes use only `Release note: none`. The PR check requires both languages otherwise.
Use plain text, with no Latin letters, ASCII digits or middle dots in Arabic. Mention the platform when
a change is specific to one. The optional comma-separated apps line (studio, viewer, tv) overrides the
title scope, e.g. `fix(viewer): …`. Without an app scope, including for `(windows)` and `(linux)`, the
generator follows project references and linked shared sources from the Windows, Linux and Tizen apps.
The shared text files (`src/AlUmmahNow.App/I18n/*.json`) decide only when no other changed file does.
Use the apps line to narrow a change in a shared project or to include packaging-only changes.

Full and preview tags both collect merged PRs after the previous full tag through the tagged commit.
The verify job generates one artifact for the three destinations. GitHub lists all three apps in both
languages. Each Microsoft Store listing gets its own notes. The signed manifest has one shared pair,
so each note names the desktop apps it affects, and an app without a change of its own gets the generic line. Whole bilingual pairs fit newest first within 1,500
UTF-16 units per language including labels and bullets. The checked-in files under
`packaging/release-notes/` and the Store release note files are generic fallbacks only.

Run `python3 scripts/whats-new.test.py` offline. With full Git history, tags and authenticated gh,
preview without writing via `python3 scripts/whats-new.py write --until origin/main`. Add
`--since v1.2.3` to set the baseline or `--out generated-notes` to write the artifact.

## What a release tag does today

Nothing fails because an owner value is missing: that step is skipped with a `::notice::` naming what is missing, and
the run stays green. The MSIX identity version is the tag's `X.Y.Z` plus `.0` (`v1.4.2` → `1.4.2.0`, stamped by
`scripts/stamp-version.py`; the Store needs the fourth part to be 0).

| Job / step | Does | Needs (else skipped with a notice) |
|---|---|---|
| `windows` → MSI, zip | per-machine MSI (WiX) and portable zip, both unsigned, into the GitHub release | — |
| `windows` → MSIX | MSIX of the viewer and Studio, artifact `msix-AlUmmahNow-Windows` / `msix-AlUmmahNow-Studio-Windows` (unsigned; this is the file the Store takes) | always built; uses the Partner Center identity when `WINDOWS_PUBLISHER` + `WINDOWS_VIEWER_PACKAGE_NAME` / `WINDOWS_STUDIO_PACKAGE_NAME` are set, a placeholder identity otherwise |
| `windows` → signed MSIX | `AlUmmahNow-Windows-<v>-x64.msix` / `AlUmmahNow-Studio-Windows-<v>-x64.msix` signed with your certificate (publisher = the certificate's subject) into the GitHub release | `WINDOWS_CERT_PFX_BASE64`, `WINDOWS_CERT_PASSWORD` |
| `msstore` | per app: uploads the MSIX to a **draft** Partner Center submission and writes the listing (`store/microsoft/<app>/<lang>/`) into it; submits for certification only when `MSSTORE_COMMIT=true` | full release tag + `MSSTORE_TENANT_ID`, `MSSTORE_SELLER_ID`, `MSSTORE_CLIENT_ID`, `MSSTORE_CLIENT_SECRET` + `MSSTORE_VIEWER_PRODUCT_ID` / `MSSTORE_STUDIO_PRODUCT_ID` + the identity values above |
| `windows` → setup | per-user setup (`-x64-Setup-unsigned.exe`) and its update package (`-x64-update.nupkg`), made by Velopack and installed, started and removed on the runner | — |
| `linux` | `.deb` and Flatpak bundle into the GitHub release | — |
| `tizen` | TPK signed with the Tizen SDK's test certificate (`-unsigned.tpk`, for developer TVs) into the GitHub release | — |
| `tizen` → Samsung-signed TPK | `AlUmmahNow-Tizen-<v>.tpk` signed with your Samsung author + distributor certificates | `TIZEN_AUTHOR_P12_BASE64`, `TIZEN_AUTHOR_PASSWORD`, `TIZEN_DISTRIBUTOR_P12_BASE64`, `TIZEN_DISTRIBUTOR_PASSWORD` |
| `qa-reads` | tags only: signs in to QA as the seeded accounts and asks every read of the viewer, Studio and Admin apps through their own clients (`QaReadCheckTests.cs`). Then it checks what the viewer's Block and Report need (`QaBlockAndReportTests.cs`): a guest's block and the server's list of reasons. An answer that cannot be read, or an empty list the seed fills, fails it, and then nothing is signed, published or sent to the Store. By hand: Actions → **CI** → Run workflow → `qa_reads`; with `qa_writes` too, the seeded viewer really blocks a channel and reports a Short, and takes both back (after a change to either, and not while an app is being released: the other apps' checks read the same accounts). A new read must be added to the check, or listed with a reason in `QaReadsTests.cs` (CI checks this) | secret `QA_SEED_PASSWORD` |
| `manifest` | `app-release.json`: every app file with its size and SHA-256. Dry runs sign and check it with a key made in the job | — |
| `sign` | signs `app-release.json`; the only job with the key, for a tag whose commit is on `main`; checks the signature against the key list in the apps | secret `UPDATE_SIGNING_KEY` in the environment `update-signing`. Without it the tag **fails** and nothing is released |
| `windows` → DPI check | `scripts/check-dpi-manifest.ps1` reads the manifest embedded in each exe (zip publish and MSIX) and fails unless it is per-monitor DPI aware (`PerMonitorV2`); without it text is blurry at 125%/150% scaling. The CI Windows workflows run it too | — |
| `windows`, `linux` → launch gate | every package of both apps is started as a person would: on Windows the portable zip, the installed MSI and the installed setup, from their own folder, on a 1920x1080 display at 150% scale (`scripts/set-dpi.ps1`); on Linux the installed `.deb` under Xvfb with a session bus (the first run caught the viewer's `.deb` missing `gstreamer1.0-gtk4`: it ended at start). Each must still run with a window after 20 s (`scripts/windows-launch-smoke.ps1`, which prints the exit code, the Application event log and the app's logs when it does not). One that does not start fails the job, so the release is never made | — |
| `release` | the GitHub release, published at once: Latest for a full tag, pre-release for a `-preview` tag, with everything above, the signed manifest (each file is checked against it) and `SHA256SUMS.txt` | — |

Pull requests that touch packaging and manual runs are dry runs: every package is built and the listing files are
checked, nothing is released or uploaded.

## Daily release

`.github/workflows/daily-release.yml` ("Daily release") runs at 03:00 America/New_York, and by hand (Actions → **Daily
release** → Run workflow). When main has commits since the last release tag and every push run of main's head (each
platform's CI, CodeQL) finished green, it says the next **full** release tag and its commit, in the log, a notice and
the run summary (`Next release: v0.1.2 on <sha>`). The tag is the patch bumped (`scripts/next-release-tag.sh`:
`v0.1.0` → `v0.1.1`; after a hand-pushed `v0.1.2-preview.N`, `v0.1.2`); `scripts/test-next-release-tag.sh` (run by
CI) checks the numbering. Otherwise it says why there is no tag today. The workflow itself pushes nothing (its
`dry_run` input is kept for callers and changes nothing).

**The daily repo check pushes the tag.** There is no tagger app (owner): a tag pushed with the workflow's
`GITHUB_TOKEN` would start no workflow. The daily repo check, an agent or the orchestrator with the admin role, reads
the tag and commit the workflow named, or runs `bash scripts/next-release-tag.sh <sha>` itself after checking main's
push runs are green, and pushes it:

```
gh api repos/Al-Ummah-Now/AlUmmahNowDesktop/git/refs -f ref=refs/tags/v0.1.2 -f sha=<main's green head>
```

That starts `release.yml` exactly like any tag, which publishes it as the Latest release on the stable update
channel. Never move or delete a tag: a release whose run fails is fixed on main and released with the next patch.

The `CI` workflows (`ci*.yml`) run on every branch and on main, not on the tag: check that they are green on that commit
before you tag it. The release waits for none of them. `obs-live.yml`, `studio-widgets-windows.yml` and `d9-spike.yml`
don't run on the tag either; they run when their own files change.

## Store listing files

Microsoft Store listing per app and language, checked in, read by the `msstore` job through
`scripts/store-listing.py`:

```
store/microsoft/<viewer|studio>/<en-us|ar-sa>/
  title.txt               ≤ 256 (must equal the name reserved in Partner Center)
  short-description.txt   ≤ 1,000
  description.txt         ≤ 10,000
  features.txt            one per line, ≤ 20 lines, ≤ 200 each
  keywords.txt            search terms, one per line, ≤ 7, ≤ 30 each, ≤ 21 words in all
  release-notes.txt       ≤ 1,500 ("What's new in this version")
```

`tests/AlUmmahNow.App.Tests/StoreListingTests.cs` (runs in CI) enforces those limits, en-us / ar-sa parity, the
copy-tone words in `CLAUDE.md`, and that the package manifests declare both languages. The privacy policy URL comes
from the repository variable `MSSTORE_PRIVACY_POLICY_URL`.

**Screenshots:** Actions → **Store screenshots** → Run workflow → download the `store-screenshots` artifact: viewer
home in en / ar × dark / light, Studio upload, videos and analytics pages in en / ar, all 1920×1080. They are taken of
the real WinUI apps on the runner's desktop in demo mode (fixture catalog `src/AlUmmahNow.App/Demo/DemoCatalogClient.cs`,
canned Studio accounts `src/AlUmmahNow.Studio/Demo/DemoBackend.cs`), never with QA or production accounts.
Partner Center has no screenshot upload in the CLI flow we use: upload them once in the listing page (they stay
across submissions).

**Privacy and data-collection answers**, drawn from the code with a source file for each:
[`store/microsoft/privacy.md`](../store/microsoft/privacy.md).

## Package identities

| App | Partner Center name to reserve | MSIX placeholder identity (no owner values) | Flatpak / deb id |
|---|---|---|---|
| Viewer | Al Ummah Now | `AlUmmahNow.Viewer.Dev`, `CN=AlUmmahNowDev` | `net.alummahnow.AlUmmahNow` / `alummahnow` |
| Studio | Al Ummah Now Studio | `AlUmmahNow.Studio.Dev`, `CN=AlUmmahNowDev` | `net.alummahnow.Studio` / `alummahnow-studio` |
| TV (Tizen) | — (Samsung Seller Office) | package `net.alummahnow.tv` | — |
| Admin | never in the Store; see `docs/ADMIN_WINDOWS.md` | `AlUmmahNow.Admin.Dev` | — |

## Owner checklist

Everything is built; these are the only things to paste or click. Each unlocks its step on the next tag. Secrets go
in GitHub → repo **Settings → Secrets and variables → Actions → Secrets**; values marked *variable* go in the
**Variables** tab of the same page (they are not secret and show in logs).

### 1. Partner Center app identities (unlocks Store-identity MSIX)

1. [Partner Center](https://partner.microsoft.com/dashboard) → Apps and games → **New product → MSIX or PWA app** →
   reserve **Al Ummah Now**; again for **Al Ummah Now Studio**.
2. For each app: Product management → **Product identity**. Copy:

| Partner Center field | Paste into | Kind |
|---|---|---|
| Package/Identity/Publisher (`CN=…`, same for both apps) | `WINDOWS_PUBLISHER` | variable |
| Package/Identity/PublisherDisplayName (if not "Al Ummah Now") | `WINDOWS_PUBLISHER_DISPLAY_NAME` | variable |
| Package/Identity/Name of Al Ummah Now | `WINDOWS_VIEWER_PACKAGE_NAME` | variable |
| Package/Identity/Name of Al Ummah Now Studio | `WINDOWS_STUDIO_PACKAGE_NAME` | variable |
| Store ID (12 characters, `9N…`) of Al Ummah Now | `MSSTORE_VIEWER_PRODUCT_ID` | variable |
| Store ID of Al Ummah Now Studio | `MSSTORE_STUDIO_PRODUCT_ID` | variable |

### 2. Microsoft Store API access (unlocks the draft submission upload)

1. Partner Center → ⚙ Account settings → **User management → Microsoft Entra applications** → *Add Microsoft Entra
   application* → create a new one → role **Manager** (or Developer). Then on that application → **Add new key**.
2. Paste:

| Value | Secret |
|---|---|
| Tenant ID (Account settings → Organization profile → Tenant, or the application page) | `MSSTORE_TENANT_ID` |
| Seller ID (Account settings → Legal info → Developer → Seller ID) | `MSSTORE_SELLER_ID` |
| Client ID of the Entra application | `MSSTORE_CLIENT_ID` |
| The key's value (shown once; renew before it expires, max 2 years) | `MSSTORE_CLIENT_SECRET` |

3. Variable `MSSTORE_PRIVACY_POLICY_URL` = the public privacy policy page (the www CMS page). Required, because both
   apps transmit personal information (see `store/microsoft/privacy.md`).
4. **First submission by hand** (Partner Center requires it before the API works): push a full release tag, download
   the `msix-AlUmmahNow-Windows` and `msix-AlUmmahNow-Studio-Windows` artifacts from the run, then in each product →
   **Start your submission**: Pricing (Free, markets), Properties (category **Photo & video**; privacy answers from
   `store/microsoft/privacy.md`), Age ratings (IARC questionnaire, answers in `store/microsoft/age-rating.md`, re-checked at every release), Packages (upload the
   MSIX), Store listings en-us and ar-sa (paste from `store/microsoft/<app>/<lang>/`, screenshots from the
   **Store screenshots** workflow),
   Submission options (justify `runFullTrust` with the sentence in `privacy.md`). Submit.
5. From the next full release tag, CI uploads each package and listing into a draft. Review it in Partner Center and
   **Submit to the Store**, or set variable `MSSTORE_COMMIT` = `true` to have CI submit it.

### 3. Code-signing certificate (unlocks signed MSIX downloads)

Not needed for the Store (the Store signs the package). Needed so a downloaded MSIX installs without Developer Mode:

- An OV or EV code-signing certificate exported as a password-protected PFX (EV/HSM-only certificates cannot be
  exported: then use Azure Trusted Signing, which needs a different signing step; ask for it when you have one).
- `base64 -i codesign.pfx | pbcopy` → secret `WINDOWS_CERT_PFX_BASE64`; its password → `WINDOWS_CERT_PASSWORD`.
- CI writes the certificate's subject into the sideload MSIX as its publisher, so no other value is needed. The same
  PFX can also serve `ADMIN_WINDOWS_CERT_PFX_BASE64` if the Admin identity uses the same subject.

### 4. Samsung TV (unlocks the Samsung-signed TPK)

1. Samsung Seller Office account (seller.samsungapps.com) with TV app distribution.
2. Tizen Studio → Certificate Manager → **Samsung** certificate profile (TV): author certificate (`author.p12`) and
   distributor certificate (`distributor.p12`, privilege *Partner* or *Public*); add a test TV's DUID for on-device
   testing.
3. Secrets: `base64 -i author.p12` → `TIZEN_AUTHOR_P12_BASE64`, its password → `TIZEN_AUTHOR_PASSWORD`;
   `base64 -i distributor.p12` → `TIZEN_DISTRIBUTOR_P12_BASE64`, its password → `TIZEN_DISTRIBUTOR_PASSWORD`.
4. Seller Office has no upload API: upload `AlUmmahNow-Tizen-<v>.tpk` from the GitHub release in Seller Office →
   Applications → **Create app** (TV), with the privacy policy URL from step 2.3.

### 5. Not automated (no plan in `docs/PLAN.md` yet)

- **Flathub**: needs a manifest that builds from source with generated NuGet sources (#15), an AppStream metainfo
  file, and a pull request to `flathub/flathub` plus domain verification of `alummahnow.net` for the
  `net.alummahnow.*` ids. The Flatpak bundle in each release is for direct install only.
- **Snap**, **winget**: not planned. winget would need the signed MSI first.

## How the apps learn of a release

Wiki epic AUN-APP-UPDATES. The viewer and Studio on Windows and Linux ask `GET /api/v1/app-config` (through Core) about
30 s after launch, every `checkHours`, and on Settings → Updates → Check now. They tell of a new version in a bar, or in a
screen when theirs is below the minimum an admin set. The screen waits for a running upload, encode or watched live stream.

- The MSI, the zip, a downloaded MSIX and Linux install nothing. The only link is compiled in
  (`UpdateInstalls.DownloadPage`: this repo's releases page) and opens in the browser; nothing in an answer can change it.
- A copy of the per-user setup on Windows installs updates itself. It downloads the manifest of the tag the server names
  (the address is made from the tag, never taken from an answer), has Core check its signature, hosts and version, checks
  the package's SHA-256, and stages it in a folder only this user can write. Everything is checked again right before it is
  installed. One owner has every end of the app (`AppEnd`): it decides whether work runs, stops the work within 10 s (uploads
  until their store is free, the details being sent, encodes), checks the update and for a second copy again, and only then
  starts the updater, which waits for the process to end. Work that does not stop installs nothing. Restart now ends the same
  way; without an updater the app starts again itself. The end of the session, or of the process, stops the work and installs
  nothing. Never while an upload, an encode or a watched live stream runs, and never
  while the app is open a second time (Velopack's updater ends every process of the folder). A refused update installs
  nothing and is reported (`update-failure`). `src/AlUmmahNow.CoreBridge.Native/SelfUpdate`,
  `src/Shared/WinUI/VelopackInstaller.cs`; an MSIX does not even carry the updater (`release.yml` checks).
- Settings → Updates has "Install updates automatically": the person's choice, else the admins' `updates.autoInstallDefault`.
- **Update test** (`update-test.yml`) installs a real setup on a Windows runner and takes it from N to N+1 both ways, and
  through everything that must not be installed, against a local server with keys made for the run.
- They carry the repo's root public key and the root-signed key list (`src/AlUmmahNow.CoreBridge.Native/UpdateKeys`,
  signed byte for byte, see `.gitattributes`), so they tell only of releases the server has verified (`signed`).
- Only builds of `release.yml` check (it alone passes `AunProd`). The Microsoft Store copy does not: the Store updates it.
- All of it is behind the server's `appUpdates` switch. Off: no bar, no screen, no Updates section.

## Keep it true

When a feature changes what the apps send (analytics, crash reports, push, comments, new uploads), update
`store/microsoft/privacy.md` and the listing files in the same PR and tell the owner to update Partner Center.
