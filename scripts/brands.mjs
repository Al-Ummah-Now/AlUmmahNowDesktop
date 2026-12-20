#!/usr/bin/env node
/**
 * One build per brand (wiki AUN-TENANTS 3.5, docs/BRANDS.md). What a brand is comes from brands/brands.json, the checked copy of
 * AlUmmahNow's packages/tenancy/brands.json; what only these apps need (data folders, upgrade codes, sign-in clients) from
 * brands/<id>/desktop.json. `testbrand` is made up: its brands/testbrand/brand.json has one entry of the same shape.
 *
 *   brands.mjs render [id]      writes the brand's files: the code's constants, MSBuild's properties, manifests, icons.
 *                               `default` (Al Ummah Now) goes to the paths its files have always had; another brand to
 *                               brands/<id>/generated, which is not committed
 *   brands.mjs check            the copy is the recorded one, every brand is complete, no identity is used twice, and what
 *                               `render default` writes is what is committed
 *   brands.mjs stale            the copy is the one on AlUmmahNow's main
 *   brands.mjs values <id> <viewer|studio|admin>   NAME='value' lines for the packaging scripts
 *
 * Build another brand with `node scripts/brands.mjs render <id>`, then `AUN_BRAND=<id> dotnet build ...`.
 */
import { createHash } from 'node:crypto';
import { cpSync, existsSync, mkdirSync, readdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { deflateSync } from 'node:zlib';

const ROOT = join(dirname(fileURLToPath(import.meta.url)), '..');
const at = (...p) => join(ROOT, ...p);
const text = (...p) => readFileSync(at(...p), 'utf8').replace(/\r\n/g, '\n');
const json = (...p) => JSON.parse(text(...p));
export const DEFAULT = 'default';
const VERSION = 1; // of brands.json's shape
const SOURCE_URL = 'https://raw.githubusercontent.com/Al-Ummah-Now/AlUmmahNow/main/packages/tenancy/brands.json';

const fail = (message) => { throw new Error(message); };
const need = (value, what) => (value === undefined || value === null || value === '' ? fail(`${what} is missing`) : value);

function file() {
	const data = json('brands', 'brands.json');
	if (data.version !== VERSION) fail(`brands.json has shape ${data.version}, these apps read ${VERSION}`);
	return data;
}

/** The brands people use, and (apart from them) the made-up one. */
export const realBrands = () => file().brands.map((b) => b.id);
const entryOf = (id) => file().brands.find((b) => b.id === id) ?? (existsSync(at('brands', id, 'brand.json')) ? json('brands', id, 'brand.json') : fail(`no brand "${id}"`));

/** A brand as these apps need it: every value checked, defaults filled in. */
export function brand(id) {
	const entry = entryOf(id);
	if (entry.id !== id) fail(`brands/${id}/brand.json is of "${entry.id}"`);
	if (!existsSync(at('brands', id, 'desktop.json'))) fail(`brands/${id}/desktop.json is missing`);
	const own = json('brands', id, 'desktop.json');
	const app = (platform, name) => need(entry.apps[platform]?.[name], `${id}: apps.${platform}.${name} in brands.json`);
	const environment = (name) => {
		const hosts = entry.environments[name].hosts;
		const host = (key) => need(hosts[key], `${id}: ${name} host "${key}" in brands.json`);
		const client = (key) => need(own.clients?.[name]?.[key], `${id}: clients.${name}.${key}`);
		return {
			api: host('api'), auth: host('auth'), adminApi: host('adminApi'), web: host('web'), shortLinks: host('shortLinks'),
			site: own.site?.[name] ?? host('web'), studioPages: own.studioPages?.[name] ?? `https://${host('web')}`,
			viewer: client('viewer'), studio: client('studio'), admin: client('admin'),
		};
	};
	const windows = (name) => ({ id: app('windows', name), ...Object.fromEntries(['exe', 'dataFolder', 'upgradeCode'].map((k) => [k, need(own.windows?.[name]?.[k], `${id}: windows.${name}.${k}`)])) });
	const linux = (name) => ({ id: app('linux', name), name: need(own.linux?.[name]?.name, `${id}: linux.${name}.name`), description: need(own.linux[name].description, `${id}: linux.${name}.description`) });
	const b = {
		id, isDefault: id === DEFAULT, name: entry.name,
		shortName: need(own.shortName, `${id}: shortName`), token: need(own.token, `${id}: token`),
		arabicFeminine: { feminine: true, masculine: false }[own.arabicGender] ?? fail(`${id}: arabicGender is "feminine" or "masculine"`),
		publisher: need(own.publisher, `${id}: publisher`), maintainer: need(own.maintainer, `${id}: maintainer`), homepage: need(own.homepage, `${id}: homepage`),
		theme: need(own.theme, `${id}: theme`), background: need(own.background, `${id}: background`), tvAccent: need(own.tvAccent, `${id}: tvAccent`),
		generatedIcons: own.generatedIcons,
		production: environment('production'), qa: environment('qa'),
		// A brand without channel sites of its own names its videos site there
		channelSites: own.channelSites ?? { domain: entry.environments.production.hosts.web, qaTest: '', stageTest: '' },
		// No updates of its own: its apps ask for none. Never another brand's, whose packages are other apps
		updates: own.updates ?? { owner: '', repo: '' },
		publisherId: need(own.windows?.publisherId, `${id}: windows.publisherId`), secretSchema: need(own.linux?.secretSchema, `${id}: linux.secretSchema`),
		windows: { viewer: windows('viewer'), studio: windows('studio') }, linux: { viewer: linux('viewer'), studio: linux('studio') },
		tv: app('samsungTv', 'viewer'), scheme: need(entry.apps.urlSchemes?.viewer, `${id}: apps.urlSchemes.viewer`),
	};
	for (const s of [b.name.en, b.name.ar, b.shortName.en, b.shortName.ar, b.publisher]) if (/["'{}<>\\$`\n]/.test(s)) fail(`${id}: "${s}" has a character that names cannot have`);
	for (const s of [b.background, b.tvAccent]) if (!/^#[0-9A-F]{6}$/.test(s)) fail(`${id}: ${s} is not #RRGGBB in capitals`);
	for (const s of [b.token, b.windows.viewer.exe, b.windows.studio.exe]) if (!/^[A-Za-z][A-Za-z0-9]*$/.test(s)) fail(`${id}: "${s}" must be letters and digits`);
	return b;
}

// ---- What is written ----

const out = (b, ...p) => ['brands', b.id, 'generated', ...p].join('/');
const xml = (s) => s.replace(/&/g, '&amp;');

const values = (b) => ({
	NAME: b.name.en, NAME_AR: b.name.ar, SHORT_EN: b.shortName.en, SHORT_AR: b.shortName.ar,
	PUBLISHER: b.publisher, PUBLISHER_ID: b.publisherId, BACKGROUND: b.background, HOMEPAGE: b.homepage,
	WINDOWS_VIEWER_ID: b.windows.viewer.id, WINDOWS_STUDIO_ID: b.windows.studio.id, WINDOWS_VIEWER_EXE: b.windows.viewer.exe, WINDOWS_STUDIO_EXE: b.windows.studio.exe,
	LINUX_VIEWER_ID: b.linux.viewer.id, LINUX_STUDIO_ID: b.linux.studio.id, LINUX_VIEWER_NAME: b.linux.viewer.name, LINUX_STUDIO_NAME: b.linux.studio.name,
	TV_ID: b.tv, TV_EXE: `${b.token}.Tizen`, ROOT: b.isDefault ? '../../' : '../../../../',
});

/** Template → where Al Ummah Now has the file, and where another brand does. */
const templates = (b) => [
	...['viewer', 'studio'].flatMap((app) => ['Package.appxmanifest', 'app.manifest'].map((f) => [`windows/${app}/${f}`, `src/AlUmmahNow.${app === 'studio' ? 'Studio.' : ''}Windows/${f}`, `windows/${app}/${f}`])),
	...['ar-sa', 'en-us'].map((l) => [`windows/viewer/Strings/${l}/Resources.resw`, `src/AlUmmahNow.Windows/Strings/${l}/Resources.resw`, `windows/viewer/Strings/${l}/Resources.resw`]),
	['windows/app.wxs', 'packaging/windows/app.wxs', 'windows/app.wxs'],
	...['viewer', 'studio'].flatMap((app) => ['yml', 'desktop'].map((e) => [`linux/${app}.${e}`, `packaging/flatpak/${b.linux[app].id}.${e}`, `flatpak/${b.linux[app].id}.${e}`])),
	['samsung/tizen-manifest.xml', 'src/AlUmmahNow.Tizen/tizen-manifest.xml', 'samsung/tizen-manifest.xml'],
].map(([from, own, other]) => ({ from, to: b.isDefault ? own : out(b, other) }));

function fill(name, b) {
	const v = values(b);
	const escape = /\.(yml|desktop)$/.test(name) ? (s) => s : xml;
	return text('brands', 'templates', name).replace(/\{\{([A-Z_]+)\}\}/g, (_, key) => escape(v[key] ?? fail(`${name}: no value {{${key}}}`)));
}

const cs = (s) => JSON.stringify(s);
const HEAD = '// <auto-generated />\n// Written by scripts/brands.mjs from brands/. Do not edit.\n';

const hosts = (e) => `new BrandHosts(\n            videosApi: ${cs(e.api)}, auth: ${cs(e.auth)}, adminApi: ${cs(e.adminApi)}, web: ${cs(e.web)}, shortLinks: ${cs(e.shortLinks)},\n            site: ${cs(e.site)}, studioPages: ${cs(e.studioPages)},\n            viewerClient: ${cs(e.viewer)}, studioClient: ${cs(e.studio)}, adminClient: ${cs(e.admin)})`;
const info = (b) => `new BrandInfo(\n        ${cs(b.id)}, ${cs(b.name.en)}, ${cs(b.name.ar)}, arabicFeminine: ${b.arabicFeminine}, channelSites: ${cs(b.channelSites.domain)},\n        production: ${hosts(b.production)},\n        qa: ${hosts(b.qa)})`;

function appBrand(b) {
	const constants = {
		Id: b.id, Name: b.name.en, ShortName: b.shortName.en, Token: b.token, Theme: b.theme, Background: b.background, TvAccent: b.tvAccent,
		ProductionShortLinks: b.production.shortLinks, QaShortLinks: b.qa.shortLinks, UrlScheme: b.scheme,
		QaTestSites: b.channelSites.qaTest, StageTestSites: b.channelSites.stageTest,
		UpdateOwner: b.updates.owner, UpdateRepo: b.updates.repo,
		WindowsViewerFolder: b.windows.viewer.dataFolder, WindowsStudioFolder: b.windows.studio.dataFolder,
		LinuxViewerId: b.linux.viewer.id, LinuxStudioId: b.linux.studio.id, LinuxViewerName: b.linux.viewer.name, LinuxStudioName: b.linux.studio.name,
		LinuxSecretSchema: b.secretSchema,
	};
	return `${HEAD}namespace AlUmmahNow.CoreBridge\n{\n    /// <summary>The brand this app is built for: the only one it knows.</summary>\n    public static class AppBrand\n    {\n`
		+ Object.entries(constants).map(([k, v]) => `        public const string ${k} = ${cs(v)};\n`).join('')
		+ `\n        public static readonly BrandInfo Current = ${info(b)};\n    }\n}\n`;
}

/** Admin is one app for every brand: it alone carries the list. A made-up brand is in its own test build only. */
function adminBrands(b) {
	const admin = adminApp();
	const all = [...new Set([...realBrands(), b.id])].map(brand);
	return `${HEAD}using AlUmmahNow.CoreBridge;\n\nnamespace AlUmmahNow.Admin.Brands;\n\n/// <summary>The Admin app's own names, the same for every brand.</summary>\npublic static class AdminApp\n{\n`
		+ Object.entries({ Name: admin.name, DataFolder: admin.dataFolder, InstanceKey: admin.instanceKey, Scheme: admin.scheme, Token: admin.exe }).map(([k, v]) => `    public const string ${k} = ${cs(v)};\n`).join('')
		+ `}\n\npublic static class AdminBrandList\n{\n    public static readonly IReadOnlyList<BrandInfo> All = new[]\n    {\n${all.map((x) => `        ${info(x)},\n`).join('')}    };\n}\n`;
}

function adminApp() {
	const own = json('brands', 'admin.json');
	const shared = file().sharedApps;
	return { ...own, id: need(shared.windows?.admin, 'sharedApps.windows.admin'), scheme: need(shared.urlSchemes?.admin, 'sharedApps.urlSchemes.admin') };
}

function props(b) {
	// Al Ummah Now's are the paths its projects always had, relative to each
	const here = '$(MSBuildThisFileDirectory)';
	const p = {
		BrandName: b.name.en, BrandPublisher: b.publisher,
		BrandWindowsViewerExe: b.windows.viewer.exe, BrandWindowsStudioExe: b.windows.studio.exe,
		BrandLinuxViewerName: b.linux.viewer.name, BrandLinuxStudioName: b.linux.studio.name, BrandTvExe: `${b.token}.Tizen`,
		BrandViewerDir: b.isDefault ? '' : `${here}windows\\viewer\\`, BrandStudioDir: b.isDefault ? '' : `${here}windows\\studio\\`,
		BrandIconsDir: b.isDefault ? '..\\..\\packaging\\icons\\' : `${here}icons\\`,
		BrandThemeDir: b.isDefault ? 'Theme\\fanous\\' : `${here}..\\theme\\`,
		BrandTvManifest: b.isDefault ? '' : `${here}samsung\\tizen-manifest.xml`,
	};
	return `<Project>\n  <!-- Written by scripts/brands.mjs from brands/. Do not edit. -->\n  <PropertyGroup>\n${Object.entries(p).map(([k, v]) => `    <${k}>${xml(v)}</${k}>\n`).join('')}  </PropertyGroup>\n</Project>\n`;
}

/** Every text file of a brand, path → contents. */
function files(b) {
	const list = new Map([[out(b, 'AppBrand.g.cs'), appBrand(b)], [out(b, 'AdminBrands.g.cs'), adminBrands(b)], [out(b, 'brand.props'), props(b)]]);
	for (const { from, to } of templates(b)) list.set(to, fill(from, b));
	return list;
}

/** The paths `render` writes text to. */
export const renderedPaths = (id) => [...files(brand(id)).keys()];

// ---- Icons ----

/** Al Ummah Now's icon files: another brand has one of the same name and size for each. */
function iconFiles(b) {
	const walk = (dir) => readdirSync(at(dir), { withFileTypes: true }).flatMap((e) => (e.isDirectory() ? walk(`${dir}/${e.name}`) : [`${dir}/${e.name}`]));
	const d = brand(DEFAULT);
	return [
		...walk('src/AlUmmahNow.Windows/Assets').map((f) => [f, `windows/viewer/Assets/${f.split('/').pop()}`]),
		...walk('src/AlUmmahNow.Studio.Windows/Assets').map((f) => [f, `windows/studio/Assets/${f.split('/').pop()}`]),
		...walk('packaging/icons').filter((f) => f.endsWith('.png')).map((f) => [f, f.slice('packaging/'.length).replace(`/${d.linux.viewer.id}.`, `/${b.linux.viewer.id}.`).replace(`/${d.linux.studio.id}.`, `/${b.linux.studio.id}.`)]),
		['src/AlUmmahNow.Studio/Assets/app-icon.png', 'windows/studio/app-icon.png'],
	];
}

const size = (png) => (png.toString('latin1', 1, 4) === 'PNG' ? [png.readUInt32BE(16), png.readUInt32BE(20)] : fail('not a PNG'));

const CRC = Array.from({ length: 256 }, (_, n) => { let c = n; for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1; return c >>> 0; });
const crc = (data) => { let c = 0xffffffff; for (const x of data) c = CRC[(c ^ x) & 255] ^ (c >>> 8); return (c ^ 0xffffffff) >>> 0; };

/** The made-up brand's mark: a plain disc. */
function disc(w, h, hex) {
	const [r, g, b] = [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16));
	const rows = Buffer.alloc(h * (1 + w * 4));
	for (let y = 0; y < h; y++) for (let x = 0; x < w; x++) if (Math.hypot(x + 0.5 - w / 2, y + 0.5 - h / 2) <= Math.min(w, h) * 0.45) rows.set([r, g, b, 255], y * (1 + w * 4) + 1 + x * 4);
	const chunk = (type, data) => { const body = Buffer.concat([Buffer.from(type), data]); const n = Buffer.alloc(8); n.writeUInt32BE(data.length, 0); n.writeUInt32BE(crc(body), 4); return Buffer.concat([n.subarray(0, 4), body, n.subarray(4)]); };
	const head = Buffer.alloc(13); head.writeUInt32BE(w, 0); head.writeUInt32BE(h, 4); head.set([8, 6, 0, 0, 0], 8);
	return Buffer.concat([Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]), chunk('IHDR', head), chunk('IDAT', deflateSync(rows)), chunk('IEND', Buffer.alloc(0))]);
}

function ico(png) {
	const head = Buffer.alloc(22); head.writeUInt16LE(1, 2); head.writeUInt16LE(1, 4); head.writeUInt16LE(1, 10); head.writeUInt16LE(32, 12); head.writeUInt32LE(png.length, 14); head.writeUInt32LE(22, 18);
	return Buffer.concat([head, png]);
}

/** What is wrong with a brand's art; none for Al Ummah Now, whose files are the list. */
function artProblems(b) {
	if (b.isDefault || b.generatedIcons) return [];
	return iconFiles(b).flatMap(([from, name]) => {
		const path = at('brands', b.id, 'art', name);
		if (!existsSync(path)) return [`brands/${b.id}/art/${name} is missing`];
		if (!name.endsWith('.png')) return [];
		const [want, has] = [size(readFileSync(at(from))), size(readFileSync(path))];
		return want.join() === has.join() ? [] : [`brands/${b.id}/art/${name} is ${has.join('x')}, not ${want.join('x')}`];
	});
}

function writeIcons(b) {
	if (b.isDefault) return;
	for (const [from, name] of iconFiles(b)) {
		const to = at(out(b, name));
		mkdirSync(dirname(to), { recursive: true });
		if (!b.generatedIcons) cpSync(at('brands', b.id, 'art', name), to);
		else writeFileSync(to, name.endsWith('.ico') ? ico(disc(256, 256, b.generatedIcons)) : disc(...size(readFileSync(at(from))), b.generatedIcons));
	}
}

// ---- Commands ----

export function render(id) {
	const b = brand(id);
	const problems = [...artProblems(b), ...themeProblems(b)];
	if (problems.length) fail(problems.join('\n'));
	if (!b.isDefault) rmSync(at('brands', id, 'generated'), { recursive: true, force: true });
	for (const [path, contents] of files(b)) {
		mkdirSync(dirname(at(path)), { recursive: true });
		writeFileSync(at(path), contents);
	}
	writeIcons(b);
	return b;
}

function themeProblems(b) {
	const dir = b.isDefault ? 'src/AlUmmahNow.App/Theme/fanous' : `brands/${b.id}/theme`;
	return ['winui/Fanous.Colors.xaml', 'winui/Fanous.Tokens.xaml', 'gtk/style.css', 'gtk/style-dark.css', `native/${b.theme}.css`, `native/${b.theme}-dark.css`]
		.filter((f) => !existsSync(at(dir, f))).map((f) => `${dir}/${f} is missing`);
}

/** Two brands with one of these would replace each other on a computer, or read each other's data. */
const identities = (b) => [b.name.en, b.token, b.windows.viewer, b.windows.studio, b.linux.viewer, b.linux.studio].flatMap((x) => (typeof x === 'string' ? [x] : [x.id, x.exe, x.dataFolder, x.upgradeCode, x.name]))
	.concat(b.tv, b.scheme, b.secretSchema, b.production.api, b.qa.api, b.production.auth, b.qa.auth, b.production.adminApi, b.qa.adminApi, b.production.web, b.qa.web, b.production.shortLinks, b.qa.shortLinks, b.production.viewer, b.production.studio, b.qa.viewer, b.qa.studio)
	.filter(Boolean).map((s) => s.toLowerCase());

/** The release workflows keep Al Ummah Now's values as they were (docs/BRANDS.md): they must be the brand's. */
function workflowProblems(b) {
	const release = text('.github', 'workflows', 'release.yml');
	const admin = adminApp();
	const wanted = [
		...['viewer', 'studio'].flatMap((app) => {
			const name = b.name.en + (app === 'studio' ? ' Studio' : '');
			const studio = app === 'studio' ? '-Studio' : '';
			return [
				`package: ${b.token}${studio}-Windows\n            product: ${name}\n            shortcut: ${app === 'studio' ? 'Studio' : b.shortName.en}\n            exe: ${b.windows[app].exe}.exe\n            dir: ${name}\n            upgrade: ${b.windows[app].upgradeCode}\n`,
				`appid: ${b.linux[app].id}\n            package: ${b.token}${studio}-Linux\n            deb: ${b.linux[app].name}\n            exe: ${b.linux[app].name}\n            description: ${b.linux[app].description}\n`,
			];
		}),
		`--repo ${b.updates.repo} `, `.repo == "${b.updates.repo}"`, `out/${b.token}-Tizen-`,
	].filter((s) => !release.includes(s)).map((s) => `release.yml has no longer:\n${s}`);
	const adminRelease = text('.github', 'workflows', 'release-admin-windows.yml');
	return [...wanted, ...[`"ProductName=${admin.name}"`, `"ExeName=${admin.exe}.exe"`, `UpgradeCode={${admin.upgradeCode}}`, `/${admin.id}/current/`].filter((s) => !adminRelease.includes(s)).map((s) => `release-admin-windows.yml has no longer ${s}`)];
}

function check() {
	const problems = [];
	const [, , , , sha] = text('brands', 'SOURCE').trim().split(' ');
	if (createHash('sha256').update(text('brands', 'brands.json')).digest('hex') !== sha) problems.push('brands/brands.json was changed here. It is a copy: change packages/tenancy in AlUmmahNow, then run scripts/sync-brands.sh');
	const ids = [...realBrands(), ...readdirSync(at('brands'), { withFileTypes: true }).filter((e) => e.isDirectory() && existsSync(at('brands', e.name, 'brand.json'))).map((e) => e.name)];
	const seen = new Map();
	for (const id of ids) {
		try {
			const b = brand(id);
			problems.push(...artProblems(b), ...themeProblems(b));
			for (const x of new Set(identities(b))) {
				if (seen.has(x)) problems.push(`"${seen.get(x)}" and "${id}" both have "${x}"`);
				seen.set(x, id);
			}
		} catch (e) { problems.push(e.message); }
	}
	if (!problems.length) {
		const b = brand(DEFAULT);
		for (const [path, contents] of files(b)) if (!existsSync(at(path)) || text(path) !== contents) problems.push(`${path} is not what brands/ says. Run: node scripts/brands.mjs render default`);
		problems.push(...workflowProblems(b));
	}
	return problems;
}

/** For bash: the packaging scripts take every name from here. */
function shell(id, app) {
	const q = (v) => `'${String(v).replace(/'/g, `'\\''`)}'`;
	if (app === 'admin') {
		const a = adminApp();
		const b = brand(DEFAULT);
		return { BRAND_PACKAGE_ID: a.id, BRAND_TITLE: a.name, BRAND_PUBLISHER: b.publisher, BRAND_EXE: a.exe, BRAND_ICON: 'src/AlUmmahNow.Admin.Windows/Assets/app.ico', q };
	}
	if (app !== 'viewer' && app !== 'studio') fail(`no such app: ${app}`);
	const b = brand(id);
	const dir = b.isDefault ? `src/AlUmmahNow.${app === 'studio' ? 'Studio.' : ''}Windows` : out(b, 'windows', app);
	return {
		BRAND_PACKAGE_ID: b.windows[app].id, BRAND_TITLE: b.name.en + (app === 'studio' ? ' Studio' : ''), BRAND_PUBLISHER: b.publisher, BRAND_EXE: b.windows[app].exe, BRAND_ICON: `${dir}/Assets/app.ico`,
		BRAND_SHORTCUT: app === 'studio' ? 'Studio' : b.shortName.en, BRAND_UPGRADE_CODE: b.windows[app].upgradeCode, BRAND_WXS: b.isDefault ? 'packaging/windows/app.wxs' : out(b, 'windows/app.wxs'),
		BRAND_LINUX_ID: b.linux[app].id, BRAND_LINUX_NAME: b.linux[app].name, BRAND_DESCRIPTION: b.linux[app].description, BRAND_MAINTAINER: b.maintainer, BRAND_HOMEPAGE: b.homepage,
		BRAND_DESKTOP: b.isDefault ? `packaging/flatpak/${b.linux[app].id}.desktop` : out(b, `flatpak/${b.linux[app].id}.desktop`), BRAND_ICONS: b.isDefault ? 'packaging/icons/hicolor' : out(b, 'icons/hicolor'), q,
	};
}

async function main([command, id, app]) {
	if (command === 'render') {
		const b = render(id ?? DEFAULT);
		console.log(`${b.name.en} (${b.id}) written`);
	} else if (command === 'check') {
		const problems = check();
		for (const p of problems) console.error(`::error::${p}`);
		if (problems.length) process.exit(1);
		console.log(`brands.json is the recorded copy; ${realBrands().join(', ')} complete; Al Ummah Now's files are what brands/ says`);
	} else if (command === 'stale') {
		const response = await fetch(SOURCE_URL);
		if (response.status === 404) return console.log('::notice::AlUmmahNow main has no packages/tenancy/brands.json yet: nothing to compare');
		if (!response.ok) fail(`could not read AlUmmahNow's brands.json: ${response.status}`);
		if ((await response.text()).replace(/\r\n/g, '\n') !== text('brands', 'brands.json')) fail('brands/brands.json is out of date. Run scripts/sync-brands.sh and commit');
		console.log('brands.json is the one on main');
	} else if (command === 'values') {
		const { q, ...all } = shell(id, app);
		console.log(Object.entries(all).map(([k, v]) => `${k}=${q(v)}`).join('\n'));
	} else fail('usage: brands.mjs render [id] | check | stale | values <id> <viewer|studio|admin>');
}

if (import.meta.url === pathToFileURL(process.argv[1] ?? '').href) main(process.argv.slice(2)).catch((e) => { console.error(`::error::${e.message}`); process.exit(1); });
