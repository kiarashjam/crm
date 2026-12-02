import { http, HttpResponse } from 'msw';
import { setupServer } from 'msw/node';
import { handlers } from './handlers';

/**
 * The browser's CORS preflight, answered as the API answers it: whatever origin, method and
 * headers it asks for (a "*" covers neither Authorization nor a request with credentials).
 * MSW 3 sends the OPTIONS a browser would before a cross-origin request with an
 * Authorization header (the tests' API is http://api.test); with no handler for it, every such
 * request failed as unhandled. Last, so a test that handles OPTIONS itself still does.
 */
const preflight = http.options('*', ({ request }) => new HttpResponse(null, {
  status: 204,
  headers: {
    'Access-Control-Allow-Origin': request.headers.get('Origin') ?? '*',
    'Access-Control-Allow-Credentials': 'true',
    'Access-Control-Allow-Methods': request.headers.get('Access-Control-Request-Method') ?? 'GET, POST, PUT, PATCH, DELETE',
    'Access-Control-Allow-Headers': request.headers.get('Access-Control-Request-Headers') ?? '*',
    'Access-Control-Max-Age': '600',
  },
}));

export const server = setupServer(...handlers, preflight);
