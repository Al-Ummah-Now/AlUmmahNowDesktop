/** A read over the network that goes on when the server or the way to it is down for a moment: GitHub answers 503 now and then. */
const WAITS = [1000, 3000, 9000];

/** Only what may be better in a moment: 5xx, 429 and network errors. Any other answer (404 too) is the answer. */
const passing = (status) => status >= 500 || status === 429;

/**
 * Reads `url`, again after each of `waits` (ms) while it cannot be read. Gives the last answer; throws the last network error.
 * @returns {Promise<{ status: number, ok: boolean, body: string }>}
 */
export async function read(url, waits = WAITS) {
	for (let attempt = 0; ; attempt++) {
		let problem;
		try {
			const response = await fetch(url, { signal: AbortSignal.timeout(20_000) });
			// The connection can also break in the middle of the body
			const body = await response.text();
			if (!passing(response.status) || attempt === waits.length) return { status: response.status, ok: response.ok, body };
			problem = response.status;
		} catch (error) {
			problem = error.cause?.code ?? error.message;
			if (attempt === waits.length) throw new Error(`could not read ${url}: ${problem}`, { cause: error });
		}
		console.log(`${url}: ${problem}, trying again in ${waits[attempt] / 1000} s`);
		await new Promise((done) => setTimeout(done, waits[attempt]));
	}
}
