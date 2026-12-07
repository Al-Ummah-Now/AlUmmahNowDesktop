// Writes the theme data Customization → Design's preview needs (Studio/Customization/Design/theme-data.json):
// the base colour roles, component parts and pairs, and the built-in theme packages' colours, from the web
// monorepo's @al-ummah/theme-packages. Run after the themes change:
//   node tools/theme-data.mjs <path to the web monorepo>
import { writeFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

const web = resolve(process.argv[2] ?? '../AlUmmahNow');
const src = join(web, 'packages/theme-packages/src');
const load = (file) => import(pathToFileURL(join(src, file)).href);
const { BASE } = await load('base.generated.ts');
const { COMPONENT_PARTS } = await load('components.ts');
const { BUILT_IN_PACKAGES } = await load('builtin-packages.generated.ts');
const { BUILT_IN_THEMES } = await load('builtins.generated.ts');

const colours = (pkg) => ({
  id: pkg.id,
  version: pkg.version,
  name: pkg.name,
  kind: pkg.kind,
  brand: pkg.tokens.brand,
  color: pkg.tokens.color,
  components: Object.fromEntries(Object.entries(pkg.components).filter(([, c]) => c.colors).map(([k, c]) => [k, c.colors])),
});

const data = {
  roles: BASE.roles.map((r) => ({ name: r.name, role: r.role, ...(r.on ? { on: r.on } : {}) })),
  parts: BASE.parts.map((p) => p.part),
  componentPairs: BASE.componentPairs,
  componentParts: COMPONENT_PARTS,
  themes: BUILT_IN_THEMES.map((t) => ({ id: t.id, version: t.version, kind: t.kind, name: t.name })),
  packages: Object.fromEntries(Object.entries(BUILT_IN_PACKAGES).map(([id, pkg]) => [id, colours(pkg)])),
};
const out = resolve('src/AlUmmahNow.Studio/Customization/Design/theme-data.json');
writeFileSync(out, JSON.stringify(data) + '\n');
console.log(`wrote ${out}: ${data.roles.length} roles, ${data.parts.length} parts, ${Object.keys(data.packages).length} packages`);
