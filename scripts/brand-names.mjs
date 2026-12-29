#!/usr/bin/env node
/**
 * No brand is named outside brands/ (wiki AUN-TENANTS, rule 6; docs/BRANDS.md).
 *   brand-names.mjs source                 fails on an Al Ummah Now name, domain or ID in the code, scripts and workflows
 *   brand-names.mjs built <brand> <dir>…   fails when an app built for another brand carries one
 */
import { execFileSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { readdirSync, readFileSync, lstatSync, statSync } from 'node:fs';
import { join } from 'node:path';
import { brand, DEFAULT, realBrands, renderedPaths } from './brands.mjs';

// Between words: a space, a no-break space, a dash, a direction mark
const GAP = '[\\s\\u00A0\\u200E\\u200F_-]{1,3}';
const NAMES = [
	new RegExp(`(Al${GAP})?Ummah${GAP}Now`), new RegExp(`(ال|لل)أمة${GAP}الآن`),
	/alummahnow\.(net|com|org|link|dev)\b/, /net\.alummahnow/,
];
// In code, an ID is a whole string ("AlUmmahNow", "alummahnow-studio", "AlUmmahNowWindows/"); AlUmmahNow.App is a namespace
const IDS = [/["'](AlUmmahNow|alummahnow)(-?(Studio|Admin|Windows|Linux|studio|admin))*["'/]/];

/** Where a name may be, and why. A rule that no longer hides anything fails, so the list cannot rot. */
const ALLOWED = [
	[/^src\/[^/]+\/Demo\//, /./, 'canned data of the demo scenes; no release has them'],
	[/^scripts\/(brands|brand-names)\.mjs$/, /./, 'the brand scripts themselves'],
	[/^\.github\/workflows\/release(-admin-windows)?\.yml$/, /./, "Al Ummah Now's release, left as it was; brands.mjs check compares its values with brands/"],
	[/^\.github\/workflows\/(ci|update-test|slow-upload|store|viewer-parity|d9|daily).*\.yml$/, /./, "CI of Al Ummah Now's build; ci-brands.yml has another brand's"],
	[/^scripts\/release-(notes\.py|files\.mjs)$/, /./, "Al Ummah Now's release page and file list"],
	[/^scripts\/(windows-.*\.ps1|linux-launch-smoke\.sh|atspi-dump\.py|crash-reporter-test\.py|update-.*|studio-.*|store-.*)$/, /./, "drive Al Ummah Now's build in CI"],
	[/^scripts\/(title-cards\.py|make-app-icons\.swift|fetch-core\.sh|sync-.*\.sh)$/, /./, "Al Ummah Now's art, or the platform's own repositories"],
	[/^src\/AlUmmahNow\.Admin\.Windows\/(Package\.appxmanifest|app\.manifest|.*\.csproj)$/, /./, 'Admin is one app for every brand, under its own name'],
	[/^scripts\/app-release\.mjs$/, /Al-Ummah-Now\/\$/, "the platform's own repositories; the same file is in each"],
	[/^src\/AlUmmahNow\.App\/Theme\/fanous\/SOURCE$/, /./, "the platform's own repository"],
];

const isComment = (line) => /^\s*(\/\/|\/?\*|#(?!!)|<!--|--)/.test(line);
const TEXT = /\.(cs|csproj|props|targets|xaml|css|json|resw|manifest|appxmanifest|xml|wxs|yml|desktop|sh|ps1|py|mjs|swift|txt)$|\/SOURCE$/;

/** Offending lines, as path:line: text. */
export function offenders(files, read) {
	const rendered = new Set(renderedPaths(DEFAULT));
	const used = new Set();
	const found = [];
	for (const file of files) {
		if (!TEXT.test(file) || rendered.has(file)) continue;
		read(file).split(/\r?\n/).forEach((line, i) => {
			if (isComment(line) || ![...NAMES, ...IDS].some((p) => p.test(line))) return;
			const rule = ALLOWED.findIndex(([path, what]) => path.test(file) && what.test(line));
			if (rule >= 0) used.add(rule);
			else found.push(`${file}:${i + 1}: ${line.trim().slice(0, 160)}`);
		});
	}
	return { found, unused: ALLOWED.filter((_, i) => !used.has(i)).map(([path, , why]) => `${path} (${why})`) };
}

function source() {
	const files = execFileSync('git', ['ls-files', '--cached', '--others', '--exclude-standard', 'src', 'scripts', 'packaging', '.github/workflows', 'Directory.Build.props', 'Directory.Build.targets'], { encoding: 'utf8' }).split('\n').filter(Boolean);
	const { found, unused } = offenders(files, (f) => readFileSync(f, 'utf8'));
	for (const f of found) console.error(`::error::names a brand: ${f}`);
	for (const u of unused) console.error(`::error::this exception hides nothing any more, remove it: ${u}`);
	if (found.length || unused.length) {
		console.error('Take the value from AppBrand (code), {brand} (texts) or $(Brand…) (MSBuild): docs/BRANDS.md');
		process.exit(1);
	}
	console.log(`no brand is named in ${files.length} files`);
}

/** The names that a file carries, read as UTF-8 and as .NET's and Windows' UTF-16. */
export function namesIn(bytes) {
	const hits = new Set();
	for (const text of [bytes.toString('utf8'), bytes.toString('utf16le'), bytes.subarray(1).toString('utf16le')]) for (const p of NAMES) { const m = text.match(p); if (m) hits.add(m[0]); }
	return [...hits];
}

// What a brand's app still carries of the platform, until its owner repository ships the change (docs/BRANDS.md)
const PLATFORM = /(^|[\\/])(AlUmmahNow\.Core\.dll|(lib)?aun[^\\/]*\.(dll|so))$/;

function built(id, dirs) {
	if (brand(id).isDefault || realBrands()[0] !== DEFAULT) throw new Error('built <another brand> <dir>');
	let count = 0;
	const bad = [];
	const sum = (bytes) => createHash('sha256').update(bytes).digest('hex');
	const art = new Set(execFileSync('git', ['ls-files', 'src/*/Assets/*', 'packaging/icons'], { encoding: 'utf8' }).split('\n').filter(Boolean).map((f) => sum(readFileSync(f))));
	for (const dir of dirs) {
		const files = statSync(dir).isDirectory() ? readdirSync(dir, { recursive: true }).map((f) => join(dir, String(f))).filter((f) => lstatSync(f).isFile()) : [dir];
		for (const f of files) {
			if (f.endsWith('.pdb')) continue;
			count++;
			const bytes = readFileSync(f);
			const names = namesIn(bytes);
			if (art.has(sum(bytes))) bad.push(`${f}: Al Ummah Now's own picture`);
			if (names.length && PLATFORM.test(f)) console.log(`::notice::Core's own file ${f} has ${names.join(', ')}`);
			else if (names.length) bad.push(`${f}: ${names.join(', ')}`);
		}
	}
	if (!count) throw new Error(`nothing under ${dirs.join(', ')}`);
	for (const b of bad) console.error(`::error::the ${id} build names Al Ummah Now in ${b}`);
	if (bad.length) process.exit(1);
	console.log(`${id}: no Al Ummah Now name, domain, ID or picture in ${count} files`);
}

const [command, id, ...dirs] = process.argv.slice(2);
if (command === 'source') source();
else if (command === 'built' && id && dirs.length) built(id, dirs);
else { console.error('usage: brand-names.mjs source | built <brand> <dir>…'); process.exit(2); }
