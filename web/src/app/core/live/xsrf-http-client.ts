import { HttpClient, type HttpRequest, type HttpResponse } from '@microsoft/signalr';

const XSRF_COOKIE = '__Host-th_xsrf';
const XSRF_HEADER = 'X-XSRF-TOKEN';

/** The double-submit token the server set (app.config.ts reads the same cookie for Angular's HttpClient). */
export function readXsrfCookie(): string | null {
  const pair = globalThis.document?.cookie.split('; ').find((c) => c.startsWith(`${XSRF_COOKIE}=`));
  return pair ? decodeURIComponent(pair.slice(XSRF_COOKIE.length + 1)) : null;
}

/**
 * SignalR's own requests (negotiate, long-polling frames) bypass Angular's HttpClient, so they miss the XSRF header it
 * adds, and the server refuses the negotiate POST with 403 `csrf` (audit 4 Nov 2026). This adds it, read on every
 * request so a reconnect after a new sign-in sends the current token.
 */
export class XsrfHttpClient extends HttpClient {
  constructor(
    private readonly inner: HttpClient,
    private readonly readToken: () => string | null = readXsrfCookie,
  ) {
    super();
  }

  override send(request: HttpRequest): Promise<HttpResponse> {
    const token = this.readToken();
    return this.inner.send(
      token ? { ...request, headers: { ...request.headers, [XSRF_HEADER]: token } } : request,
    );
  }

  override getCookieString(url: string): string {
    return this.inner.getCookieString(url);
  }
}
