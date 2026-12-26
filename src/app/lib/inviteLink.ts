import { safeReturnTo } from '@/app/api/signIn';
import { workspaceOfLink } from '@/app/lib/workspaceLink';

/** The page an invitation email links to, with the invitation's token in `?token=`. */
export const INVITE_ACCEPT_PATH = '/invites/accept';

/** The page Claude sends people to, with its challenge: 43 characters of base64url, or none. */
const CONNECT_CLAUDE = /^\/connect-claude(\/[\w-]{43})?$/;

/**
 * Where to go after signing in, when signing in interrupted opening an invitation link or
 * the page that lets Claude in.
 *
 * RequireAuth sends a signed-out visitor to /login with the location they asked for
 * in `state.from`. Login used to ignore it, so the token in the link was lost and the
 * invitation could no longer be accepted. Only these two pages open by themselves, and only
 * as an in-app path: any other returns null (see `pageAskedFor`).
 */
export function pageToResume(state: unknown): string | null {
  const from = (state as { from?: unknown } | null | undefined)?.from;
  if (!from || typeof from !== 'object') return null;
  const { pathname, search } = from as { pathname?: unknown; search?: unknown };
  if (typeof pathname === 'string' && CONNECT_CLAUDE.test(pathname)) return pathname;
  if (pathname !== INVITE_ACCEPT_PATH) return null;
  const query = typeof search === 'string' && search.startsWith('?') ? search : '';
  return `${INVITE_ACCEPT_PATH}${query}`;
}

/** Any page somebody opened while signed out, by a link from an email or from Claude: its path in the app, with what was filtered, or null. */
export function pageAskedFor(state: unknown): string | null {
  const from = (state as { from?: unknown } | null | undefined)?.from;
  if (!from || typeof from !== 'object') return null;
  const { pathname, search } = from as { pathname?: unknown; search?: unknown };
  if (typeof pathname !== 'string') return null;
  return safeReturnTo(typeof search === 'string' && search.startsWith('?') ? `${pathname}${search}` : pathname);
}

/**
 * Where a finished sign-in goes, for the page it was started from. An invitation, the page that lets Claude in, a page
 * whose link names its workspace and one of the workspace the person stays in open at once. Every other page is read in a
 * workspace, and which one is chosen on the workspaces page: it comes first, as after any sign-in, and leads on
 * (`state.from`, see `returnPath`).
 */
export function landing(page: string | null | undefined, staysInWorkspace = false): { to: string; state?: { from: string } } | null {
  const path = safeReturnTo(page);
  if (!path) return null;
  const opensAtOnce = staysInWorkspace || workspaceOfLink(path) !== null || CONNECT_CLAUDE.test(path) || path === INVITE_ACCEPT_PATH || path.startsWith(`${INVITE_ACCEPT_PATH}?`);
  return opensAtOnce ? { to: path } : { to: '/organizations', state: { from: path } };
}
