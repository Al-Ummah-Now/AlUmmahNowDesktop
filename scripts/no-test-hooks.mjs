#!/usr/bin/env node
/**
 * no-test-hooks.mjs <dir> [--expect]: fails when a built app carries a test or automation hook. Two kinds:
 *  - the update test's (UPDATE_TEST: a root key and a server taken from the environment, AUN_UPDATE_TEST_*);
 *  - the demo and automation hooks (DEMO_HOOKS: AUN_DEMO, AUN_AUTOMATION, a fake sign-in, ...; AlUmmahNow.App.Demo.DemoHooks),
 *    found as any environment name that starts with AUN_ and is not one of ALLOWED.
 * `--expect` is the opposite, so the update test proves this check can see both kinds.
 */
import { readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { brand } from './brands.mjs';

// What a release may read from the environment: README.md tells pre-release testers to set AUN_ENV=prod.
const ALLOWED = new Set(['AUN_ENV']);
const UPDATE_TEST = 'AUN_UPDATE_TEST_';
// Another brand's app has an assembly name of its own
const BRAND = process.env.AUN_BRAND || 'default';
const BRAND_APPS = BRAND === 'default' ? [] : Object.values(brand(BRAND).windows).map((w) => w.exe);
const PREFIX = Buffer.from('AUN_', 'utf16le'); // .NET keeps string literals as UTF-16

/** Every AUN_NAME that an assembly keeps as a string literal. */
function hookNames(bytes) {
	const names = new Set();
	for (let at = bytes.indexOf(PREFIX); at >= 0; at = bytes.indexOf(PREFIX, at + 1)) {
		let end = at;
		while (end + 1 < bytes.length && bytes[end + 1] === 0 && /[A-Z0-9_]/.test(String.fromCharCode(bytes[end]))) end += 2;
		names.add(bytes.toString('utf16le', at, end));
	}
	return names;
}

const isDemo = (name) => !name.startsWith(UPDATE_TEST) && !ALLOWED.has(name);

const [dir, flag] = process.argv.slice(2);
const dlls = readdirSync(dir, { recursive: true }).map(String).filter((f) => /(^|[\\/])AlUmmahNow[^\\/]*\.dll$/.test(f) || BRAND_APPS.some((exe) => f.endsWith(`${exe}.dll`)));
if (!dlls.some((f) => f.endsWith('AlUmmahNow.CoreBridge.Native.dll'))) throw new Error(`no AlUmmahNow.CoreBridge.Native.dll under ${dir}`);
const found = new Map(dlls.map((f) => [f, hookNames(readFileSync(join(dir, f)))]));
const withUpdateTest = [...found].filter(([, names]) => [...names].some((n) => n.startsWith(UPDATE_TEST))).map(([f]) => f);
const withDemo = [...found].filter(([, names]) => [...names].some(isDemo)).map(([f, names]) => `${f} (${[...names].filter(isDemo).sort().join(', ')})`);
if (flag === '--expect') {
	// Both the app and the bridge have update hooks of their own: a check that sees only one would miss a release built with the other
	if (withUpdateTest.length < 2 || !withDemo.length) {
		console.error(`::error::test hooks not found where they should be (update test: ${withUpdateTest.join(', ') || 'none'}; demo: ${withDemo.join(', ') || 'none'})`);
		process.exit(1);
	}
	console.log(`test build: ${withUpdateTest.join(', ')}; demo hooks in ${withDemo.join(', ')}`);
} else {
	if (withUpdateTest.length) console.error(`::error::update test hooks in ${withUpdateTest.join(', ')}`);
	if (withDemo.length) console.error(`::error::demo and automation hooks in ${withDemo.join('; ')}`);
	if (withUpdateTest.length || withDemo.length) process.exit(1);
	console.log(`no test, demo or automation hooks in ${dlls.length} assemblies`);
}
