# Brands

One build per brand for the viewer, Studio and the Samsung TV app; one Admin for all of them (wiki AUN-TENANTS, 2, 3.5 and 6).
Al Ummah Now is the brand `default`. Its package IDs, data folders, signing, update feed, file names and links never change.

## Where a brand's values are

| File | What |
|---|---|
| `brands/brands.json` | Names, hosts, links, store and app IDs. A copy of `packages/tenancy/brands.json` in AlUmmahNow: never edit it, run `scripts/sync-brands.sh`. `brands/SOURCE` records the commit and checksum. |
| `brands/<id>/desktop.json` | What only these apps need: sign-in clients, data folders, upgrade codes, Linux names, theme, TV colour, update repository. |
| `brands/<id>/theme/`, `brands/<id>/art/` | The theme's files and the icons (same names and sizes as Al Ummah Now's). |
| `brands/<id>/store/microsoft/` | The Microsoft Store listing. Al Ummah Now's stays in `store/microsoft/`. |
| `brands/admin.json` | Admin's own name and folders, the same for every brand. |
| `brands/templates/` | Manifests, Flatpak and desktop files with `{{…}}` for the values. |

`node scripts/brands.mjs render <id>` writes the constants (`AppBrand`), the MSBuild properties, manifests and icons. Al Ummah Now's
go to the paths they always had and are committed; another brand's go to `brands/<id>/generated`, which is not.

```
node scripts/brands.mjs render testbrand
AUN_BRAND=testbrand dotnet build src/AlUmmahNow.Linux -c Release
```

## Writing code

- Never write a brand's name, domain or ID in code, scripts or packaging: CI refuses it (`scripts/brand-names.mjs source`). Use
  `AppBrand` in code, `{brand}` in `en.json` and `ar.json`, `$(Brand…)` in MSBuild.
- Arabic: a prefix cannot always be joined to a name. `{brandFor}` is the name with «لـ» («للأمة الآن», «لنور», «لـVideoHat»);
  `{brandWord:feminine|masculine}` picks the verb or adjective that agrees. «في {brand}» needs nothing.
- `brands/testbrand` is made up. `ci-brands.yml` builds it once on Linux and once on Windows, and fails if its apps name Al Ummah Now.

## Adding a brand

1. Add it to the registry in AlUmmahNow, then `scripts/sync-brands.sh`.
2. Write `brands/<id>/desktop.json`, its theme, art and store listing. `node scripts/brands.mjs check` says what is missing and
   refuses an ID, folder, host or client that another brand has.
3. Give it a release. `release.yml` and `release-admin-windows.yml` still build Al Ummah Now only, on purpose: they hold its signing
   and update keys. `brands.mjs check` fails if their values stop matching `brands/`. Another brand needs its own store records,
   certificates, and, for updates outside the stores, its own release repository and update keys.

A brand with no `updates` in `desktop.json` asks for no update. It must never use another brand's feed: the signed update list does
not say which brand it is of, so the app would install the other brand's.

## Admin

One app, one package, one sign-in scheme. `AdminBrands` has the list, remembers the open brand in `brand.json`, and gives each brand
a folder with its own sign-in, settings, push registration and log. Al Ummah Now's is the app's folder itself; another brand's is
`aun-tenants/<id>/` in it (the core's layout, and Tools'). A token of another brand counts as signed out. Switching ends the push
registration and starts the app again, so nothing of one brand stays in memory.

Choosing a brand is hidden until its design is approved: `AdminBrands.ChooserApproved` is false, and the app offers Al Ummah Now
only. With it on and more than one brand, the bar has a brand box. Push messages do not say their brand yet; an app registers for
the open brand only.

## The core

These apps use a core from before tenants. AlUmmahNowCore #101 adds them; when it is released:

1. Set the version and checksum in `scripts/fetch-core.sh` and `Directory.Packages.props`.
2. Merge `feat/tenants-core`, which passes a `Tenant` to every core constructor: `AuthManager.ForTenant` (Studio, Admin),
   `ApiClient.ForTenant` (duplicates, updates), `UploadEngine.OpenForTenant`, `TelemetryClient.ForTenant`. These apps do not use the
   core's offline queue, sync engine, download store or activity log.
3. Paths stay the same for every brand: the core moves another brand's to `aun-tenants/<id>/` and leaves Al Ummah Now's alone.
4. That branch also removes `BrandToken` from Admin: the core refuses another brand's token itself (`Unauthorized`, code `wrong_tenant`).

A brand other than `default` can only sign in once the auth server puts `tenant_id` in its tokens.

## TVs

Samsung is `src/AlUmmahNow.Tizen`. There is no LG (webOS) app in any repository yet; when there is, it needs the same values.
