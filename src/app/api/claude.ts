// The door for Claude (docs/CLAUDE_CONNECTION.md): what the page /connect-claude shows and
// sends, and the workspace's switch. Refusals are told apart by their code, never by their words.

import { ApiError, authFetchJson, type RequestOptions } from './apiClient';

export type ClaudeAccess = 'read' | 'change';

export interface ClaudeStatus {
  /** Whether people may also allow changes. */
  changes: boolean;
  /** Where "Cancel" goes. */
  cancelTo: string;
  account: { name: string; email: string };
  /** Those that still work. `place` is the workspace's name. */
  connections: { access: ClaudeAccess; place: string; since: string; lastUsed: string | null; until: string }[];
  /** `owner` is an address: two workspaces can have the same name. `ssoSignInNeeded`: this sign-in is not enough for it. */
  places: { id: string; name: string; open: boolean; owner: string; ssoSignInNeeded: boolean }[];
  /** They signed in too long ago to allow a connection. */
  signInAgain: boolean;
  /** They run CadenceE, and so may open a workspace to Claude. Closing one takes managing it. */
  mayOpen: boolean;
}

export const getClaude = (req?: RequestOptions) => authFetchJson<ClaudeStatus>('/api/assistant', { signal: req?.signal });

export const allowClaude = (request: { challenge: string; access: ClaudeAccess; places: string[] }) =>
  authFetchJson<{ continueTo: string }>('/api/assistant/allow', { method: 'POST', body: JSON.stringify(request) });

export const disconnectClaude = () => authFetchJson<void>('/api/assistant', { method: 'DELETE' });

export const setClaudeForTeam = (organizationId: string, on: boolean) =>
  authFetchJson<void>(`/api/organizations/${organizationId}/claude`, { method: 'PUT', body: JSON.stringify({ on }) });

/** Why the server refused ("not_open", "sign_in_again", …); null for any other failure. */
export function claudeRefusal(error: unknown): string | null {
  const code = error instanceof ApiError ? error.code : undefined;
  return code?.startsWith('AssistantDoor.') ? code.slice('AssistantDoor.'.length) : null;
}
