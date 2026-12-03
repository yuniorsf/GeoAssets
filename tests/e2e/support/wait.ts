import { test } from '@playwright/test';
import { mapTimeoutMs } from './env';

export interface PollOptions {
  /** How long to wait (default the map timeout, E2E_MAP_TIMEOUT_MS). */
  readonly timeout?: number;
  /** What else to report when the wait fails — the map's state, the tile requests seen — read once, after the timeout. */
  readonly diagnose?: () => Promise<unknown>;
}

const intervals = [100, 250, 500, 1_000];

/**
 * XD01-570: the one wait of the map and tile expectations. Polls `probe` until `accept` takes its value (a probe that
 * throws — the map not created yet — counts as not yet) or the timeout passes, as a boxed step of the test (the trace and
 * report show what was waited for and how long). It returns the accepted value and records the wait's duration as a
 * `map-wait` annotation of the test; when it times out it fails with the elapsed time, the last values observed and
 * `diagnose`'s answer, also attached to the test as `map-wait-failure.json`.
 */
export async function pollUntil<T>(what: string, probe: () => Promise<T>, accept: (value: T) => boolean, options: PollOptions = {}): Promise<T> {
  const timeout = options.timeout ?? mapTimeoutMs;
  return test.step(`wait: ${what}`, async () => {
    const started = Date.now();
    const observed: string[] = [];
    const observe = (text: string) => {
      if (observed.at(-1) !== text) observed.push(text);
      if (observed.length > 5) observed.shift();
    };
    for (let attempt = 0; ; attempt++) {
      try {
        const value = await probe();
        if (accept(value)) {
          test.info().annotations.push({ type: 'map-wait', description: `${what}: ${Date.now() - started} ms` });
          return value;
        }
        observe(describe(value));
      } catch (error) {
        observe(`(probe failed: ${error instanceof Error ? error.message.split('\n')[0] : String(error)})`);
      }
      const elapsed = Date.now() - started;
      if (elapsed >= timeout) {
        const diagnosis = options.diagnose ? await options.diagnose().catch(error => `(diagnosis failed: ${String(error)})`) : undefined;
        const report = { what, elapsedMs: elapsed, timeoutMs: timeout, attempts: attempt + 1, lastObserved: observed, diagnosis };
        await test.info().attach('map-wait-failure.json', { body: JSON.stringify(report, null, 2), contentType: 'application/json' });
        throw new Error([
          `Timed out waiting until ${what}: ${elapsed} ms elapsed (timeout ${timeout} ms, E2E_MAP_TIMEOUT_MS), ${attempt + 1} probes.`,
          `Last observed (oldest first): ${observed.join(' → ')}`,
          ...(diagnosis === undefined ? [] : [`Diagnosis: ${describe(diagnosis)}`]),
        ].join('\n'));
      }
      await new Promise(resolve => setTimeout(resolve, Math.min(intervals[Math.min(attempt, intervals.length - 1)], timeout - elapsed)));
    }
  }, { box: true });
}

function describe(value: unknown): string {
  const text = typeof value === 'string' ? value : JSON.stringify(value);
  return text === undefined ? String(value) : text.length > 2_000 ? `${text.slice(0, 2_000)}…` : text;
}
