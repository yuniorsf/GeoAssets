import type { BrowserContext, Response } from '@playwright/test';

export interface Exchange {
  readonly url: string;
  readonly status: number;
  readonly authorization: string | undefined;
}

/**
 * Records the context's responses whose URL matches — the page's and its workers' (MapLibre fetches tiles from its
 * worker) — with the request's Authorization header, so a spec can assert a request was sent with the bearer token.
 */
export class NetworkLog {
  private readonly exchanges: Exchange[] = [];

  constructor(context: BrowserContext, private readonly filter: (url: URL) => boolean) {
    context.on('response', response => void this.record(response));
  }

  private async record(response: Response): Promise<void> {
    const url = new URL(response.url());
    if (!this.filter(url)) return;
    const headers = await response.request().allHeaders().catch(() => ({} as Record<string, string>));
    this.exchanges.push({ url: response.url(), status: response.status(), authorization: headers['authorization'] });
  }

  matching(pattern: RegExp): Exchange[] {
    return this.exchanges.filter(e => pattern.test(new URL(e.url).pathname));
  }
}
