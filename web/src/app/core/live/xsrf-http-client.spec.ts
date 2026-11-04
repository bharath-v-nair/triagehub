import { HttpClient, type HttpRequest, HttpResponse } from '@microsoft/signalr';
import { XsrfHttpClient } from './xsrf-http-client';

class Recorder extends HttpClient {
  readonly sent: HttpRequest[] = [];
  override send(request: HttpRequest): Promise<HttpResponse> {
    this.sent.push(request);
    return Promise.resolve(new HttpResponse(200, 'OK', '{}'));
  }
}

describe('XsrfHttpClient', () => {
  it('adds the XSRF header to the hub negotiate POST, as HttpClient does on every write', async () => {
    const inner = new Recorder();
    const client = new XsrfHttpClient(inner, () => 'token-1');
    await client.post('/api/v1/hubs/live/negotiate?negotiateVersion=1', {
      headers: { 'X-Requested-With': 'XMLHttpRequest' },
    });
    expect(inner.sent[0].headers).toEqual({
      'X-Requested-With': 'XMLHttpRequest',
      'X-XSRF-TOKEN': 'token-1',
    });
  });

  it('reads the cookie on every request, so a reconnect after sign-in sends the new token', async () => {
    const inner = new Recorder();
    let token = 'before';
    const client = new XsrfHttpClient(inner, () => token);
    await client.post('/negotiate');
    token = 'after';
    await client.post('/negotiate');
    expect(inner.sent.map((r) => r.headers?.['X-XSRF-TOKEN'])).toEqual(['before', 'after']);
  });

  it('sends no header when there is no cookie yet', async () => {
    const inner = new Recorder();
    await new XsrfHttpClient(inner, () => null).post('/negotiate');
    expect(inner.sent[0].headers ?? {}).not.toHaveProperty('X-XSRF-TOKEN');
  });
});
