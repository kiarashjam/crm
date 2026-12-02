import { vi } from 'vitest';

/** One request the app sent: as it called fetch with it. */
export interface SeenRequest {
  method: string;
  path: string;
  search: string;
  /** The body as sent: the JSON string the app builds, or '' with none. */
  body: string;
  headers: Headers;
}

/**
 * Hands every request the app sends through fetch to `onRequest`, at the call itself, so a test
 * can read it as soon as the call returns. MSW 3 no longer waits for its own 'request:start'
 * listeners, and hands them the request with its body already read, so a body recorded there
 * arrived late and empty. The browser's CORS preflight never passes through here (MSW 3 adds it
 * below fetch). Call the returned function in afterEach.
 */
export function recordRequests(onRequest: (seen: SeenRequest) => void): () => void {
  const original = globalThis.fetch;
  const spy = vi.spyOn(globalThis, 'fetch').mockImplementation((input: RequestInfo | URL, init?: RequestInit) => {
    const request = new Request(input, init);
    const url = new URL(request.url);
    const body = init?.body;
    onRequest({
      method: request.method,
      path: url.pathname,
      search: url.search,
      body: typeof body === 'string' ? body : '',
      headers: request.headers,
    });
    return original(input, init);
  });
  return () => spy.mockRestore();
}
