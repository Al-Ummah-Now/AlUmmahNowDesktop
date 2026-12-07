// Writes the expected channel-colour derivations (tests/AlUmmahNow.Studio.Tests/Fixtures/accent-golden.json) from the
// web monorepo's @al-ummah/theme-packages, so ThemeEngineTests hold the C# port to the web library. Run with theme-data.mjs:
//   node tools/accent-golden.mjs <path to the web monorepo>
import { writeFileSync } from "node:fs";
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';
const web = resolve(process.argv[2] ?? "../AlUmmahNow");
const src = join(web, 'packages/theme-packages/src');
const load = (f) => import(pathToFileURL(join(src, f)).href);
const { BUILT_IN_PACKAGES } = await load('builtin-packages.generated.ts');
const { deriveChannelAccent, clampContrast, hexToOklch, oklchToHex } = await load('channel-accent.ts');
const accents = [null, '#1f8a70', '#ffcc00', '#ff0000', '#0000ff', '#888888', '#ffffff', '#000000', '#c2185b', '#00bcd4'];
const cases = [];
for (const id of Object.keys(BUILT_IN_PACKAGES)) for (const accent of accents) for (const modes of ['both', 'light', 'dark']) {
  const r = deriveChannelAccent(BUILT_IN_PACKAGES[id], accent, modes);
  cases.push({ id, accent, modes, tokens: r.tokens, checks: Object.fromEntries(Object.entries(r.checks).map(([m, cs]) => [m, cs.map((c) => [c.fg, c.bg, Math.round(c.ratio * 1000) / 1000, c.min])])), clamped: r.clamped, fellBack: r.fellBack });
}
const clamps = [['#1f8a70', ['#ffffff'], 7], ['#ffcc00', ['#ffffff', '#f7f1e8'], 4.5], ['#123456', ['#000000'], 3]].map(([h, a, m]) => [h, a, m, clampContrast(h, a, m)]);
writeFileSync(resolve("tests/AlUmmahNow.Studio.Tests/Fixtures/accent-golden.json"), JSON.stringify({ cases, clamps, oklch: ['#1f8a70', '#ff0000', '#ffffff'].map((h) => [h, oklchToHex({ ...hexToOklch(h), l: 0.4 })]) }));
