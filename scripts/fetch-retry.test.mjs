import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { readFileSync } from 'node:fs';
import { createServer } from 'node:http';
import { dirname, join } from 'node:path';
import { after, before, beforeEach, test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { read } from './fetch-retry.mjs';

const HERE = dirname(fileURLToPath(import.meta.url));
const WAITS = [5, 10, 15];
let server, url, answers, asked;

before(async () => {
	server = createServer((_, response) => {
		const answer = answers[Math.min(asked++, answers.length - 1)];
		if (answer === 'cut') return response.socket.destroy();
		if (answer === 'half') return response.writeHead(200, { 'content-length': 100 }).write('half', () => response.socket.destroy());
		response.writeHead(answer).end(`answer ${answer}`);
	});
	await new Promise((done) => server.listen(0, '127.0.0.1', done));
	url = `http://127.0.0.1:${server.address().port}/`;
});
after(() => server.close());
beforeEach(() => { asked = 0; });

for (const passing of [500, 502, 503, 429, 'cut', 'half'])
	test(`${passing} is tried again`, async () => {
		answers = [passing, passing, 200];
		assert.deepEqual(await read(url, WAITS), { status: 200, ok: true, body: 'answer 200' });
		assert.equal(asked, 3);
	});

for (const final of [200, 400, 403, 404])
	test(`${final} is the answer at once`, async () => {
		answers = [final, 200];
		assert.equal((await read(url, WAITS)).status, final);
		assert.equal(asked, 1);
	});

test('a server that stays down is given up on, with what it said', async () => {
	answers = [503];
	assert.deepEqual(await read(url, WAITS), { status: 503, ok: false, body: 'answer 503' });
	assert.equal(asked, 4);
	asked = 0;
	answers = ['cut'];
	await assert.rejects(read(url, WAITS), /could not read http/);
	assert.equal(asked, 4);
});

/** `brands.mjs stale` with these answers from GitHub, one after the other. */
function stale(...replies) {
	const stub = `const replies = ${JSON.stringify(replies)}; let n = 0;
		globalThis.fetch = async () => { const [status, body] = replies[n++]; return new Response(body, { status }); };
		process.on('exit', () => console.log('asked ' + n));`;
	const run = spawnSync(process.execPath, ['--import', `data:text/javascript,${encodeURIComponent(stub)}`, join(HERE, 'brands.mjs'), 'stale'], { encoding: 'utf8' });
	return { code: run.status, said: run.stdout + run.stderr, asked: Number(/asked (\d)/.exec(run.stdout)?.[1]) };
}
const copy = readFileSync(join(HERE, '..', 'brands', 'brands.json'), 'utf8').replace(/\r\n/g, '\n');

test('the brands check goes on after a 503', () => {
	const { code, asked, said } = stale([503, ''], [200, copy]);
	assert.deepEqual([code, asked], [0, 2], said);
});

test('the brands check fails at once when the file is gone or another one', () => {
	const gone = stale([404, ''], [200, copy]);
	assert.deepEqual([gone.code, gone.asked], [1, 1], gone.said);
	assert.match(gone.said, /404/);
	const other = stale([200, copy + ' '], [200, copy]);
	assert.deepEqual([other.code, other.asked], [1, 1], other.said);
	assert.match(other.said, /out of date/);
});
