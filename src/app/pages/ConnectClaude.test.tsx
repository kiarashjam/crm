// The page where a person lets Claude in: who they are and what it will do stands there, only
// looking things up is chosen beforehand, "Allow" goes back to Claude with what the server
// answered, "Cancel" goes back with nothing. A sign-in too long ago asks for a new one and
// comes back here. Without a challenge it shows what is connected, and ends it.

import { afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import { http, HttpResponse } from 'msw';
import { server } from '@/test/mocks/server';
import { withQueries } from '@/test/queryWrapper';
import { getAuthToken } from '@/app/lib/auth';
import { pageToResume } from '@/app/lib/inviteLink';
import { I18nProvider, loadCatalogue } from '@/app/i18n';
import type { ClaudeStatus } from '@/app/api/claude';

const leave = vi.hoisted(() => ({ leaveFor: vi.fn() }));
vi.mock('@/app/lib/leavePage', () => leave);

const ConnectClaude = (await import('./ConnectClaude')).default;

const BASE = 'http://api.test';
const CHALLENGE = 'x'.repeat(43);
const PAGE = `/connect-claude/${CHALLENGE}`;
const BACK = 'https://claude.example.com/connect/back/crm';
const LAKE = { id: 'org-lake', name: 'Lake Club', open: true, owner: 'nora@example.com', ssoSignInNeeded: false };
const HILL = { ...LAKE, id: 'org-hill', name: 'Hill Club', open: false };
const STATUS: ClaudeStatus = {
  changes: true, cancelTo: BACK, account: { name: 'Anna Muster', email: 'anna@example.com' },
  connections: [], places: [HILL, LAKE], mayOpen: false, signInAgain: false,
};
const CONNECTION = { access: 'change', place: 'Lake Club', since: '2026-12-01T09:00:00Z', lastUsed: null, until: '2027-03-01T09:00:00Z' } as const;

const refusal = (reason: string) => HttpResponse.json({ error: 'No', errorCode: `AssistantDoor.${reason}`, errorType: reason }, { status: 403 });

let sent: unknown[];

/** What the server answers: `status` for what the page shows, `allow` for "Allow". */
interface Answers { status?: Partial<ClaudeStatus> | 'not_open'; allow?: () => Response }

function answers({ status = {}, allow = () => HttpResponse.json({ continueTo: `${BACK}?code=abc` }) }: Answers = {}) {
  server.use(
    http.get(`${BASE}/api/assistant`, () => (status === 'not_open' ? refusal('not_open') : HttpResponse.json({ open: true, ...STATUS, ...status }))),
    http.post(`${BASE}/api/assistant/allow`, async ({ request }) => {
      sent.push(await request.json());
      return allow();
    }),
  );
}

function LoginStub() {
  return <p>Sign-in page, then {pageToResume(useLocation().state)}</p>;
}

const show = (path = PAGE) => render(
  <I18nProvider>
    {withQueries(
      <MemoryRouter initialEntries={[path]}>
        <Routes>
          <Route path="/connect-claude" element={<ConnectClaude />} />
          <Route path="/connect-claude/:challenge" element={<ConnectClaude />} />
          <Route path="/login" element={<LoginStub />} />
        </Routes>
      </MemoryRouter>,
    )}
  </I18nProvider>,
);
const press = async (name: string) => userEvent.click(await screen.findByRole('button', { name }));

beforeAll(async () => {
  await loadCatalogue('fr');
  await loadCatalogue('de');
});

beforeEach(() => {
  localStorage.clear();
  sessionStorage.clear();
  vi.stubEnv('VITE_API_URL', BASE);
  localStorage.setItem('aci_token', 'session');
  localStorage.setItem('aci_user', JSON.stringify({ id: 'u1', name: 'Anna Muster', email: 'anna@example.com', emailVerified: true }));
  // The account never picked a language: this browser's choice stays.
  server.use(http.get(`${BASE}/api/settings/language`, () => HttpResponse.json({ language: null })));
  leave.leaveFor.mockReset();
  sent = [];
});

afterEach(() => {
  vi.unstubAllEnvs();
  vi.unstubAllGlobals();
});

describe('letting Claude in', () => {
  it('says who is signed in and what Claude will do, and only looks things up unless told otherwise', async () => {
    answers();
    show();

    expect(await screen.findByText('Anna Muster')).toBeInTheDocument();
    expect(screen.getByText(/anna@example\.com/)).toBeInTheDocument();
    expect(screen.getByText(/look up what you may see yourself/)).toBeInTheDocument();
    expect(screen.getByRole('radio', { name: 'Only look things up' })).toBeChecked();
    // The workspace that lets Claude in is ticked; the other is listed, and cannot be.
    expect(screen.getByRole('checkbox', { name: 'Lake Club' })).toBeChecked();
    expect(screen.getByRole('checkbox', { name: 'Hill Club Not open to Claude' })).toBeDisabled();
    expect(sent).toEqual([]);

    await press('Allow');
    await waitFor(() => expect(leave.leaveFor).toHaveBeenCalledWith(`${BACK}?code=abc`));
    expect(sent).toEqual([{ challenge: CHALLENGE, access: 'read', places: ['org-lake'] }]);
    // The browser is leaving: a second press would make a second code.
    expect(screen.getByRole('button', { name: 'Going back to Claude…' })).toBeDisabled();
  });

  it('makes one code when Allow is pressed twice in one moment, and another one only after a failure', async () => {
    let works = false;
    answers({ allow: () => (works ? HttpResponse.json({ continueTo: `${BACK}?code=abc` }) : HttpResponse.json({ error: 'No' }, { status: 500 })) });
    show();
    const allow = await screen.findByRole('button', { name: 'Allow' });
    act(() => { allow.click(); allow.click(); });
    expect(await screen.findByRole('alert')).toBeInTheDocument();
    expect(sent).toHaveLength(1);

    works = true;
    act(() => { allow.click(); allow.click(); });
    await waitFor(() => expect(leave.leaveFor).toHaveBeenCalledWith(`${BACK}?code=abc`));
    expect(sent).toHaveLength(2);
  });

  it('starts afresh when Back shows the page as it was left, and only then', async () => {
    const reload = vi.fn();
    vi.stubGlobal('location', { host: 'crm.example.com', reload });
    answers();
    const { unmount } = show();
    await screen.findByRole('button', { name: 'Allow' });
    const shown = (persisted: boolean) => fireEvent(window, Object.assign(new Event('pageshow'), { persisted }));

    shown(false);
    expect(reload).not.toHaveBeenCalled();
    shown(true);
    expect(reload).toHaveBeenCalledTimes(1);
    unmount();
    shown(true);
    expect(reload).toHaveBeenCalledTimes(1);
  });

  it('lets Claude into every workspace of theirs, unless they leave one out', async () => {
    answers({ status: { places: [LAKE, { ...HILL, open: true }] } });
    show();
    expect(await screen.findByRole('checkbox', { name: 'Hill Club' })).toBeChecked();
    expect(screen.getByRole('checkbox', { name: 'Lake Club' })).toBeChecked();
    await press('Allow');
    await waitFor(() => expect(sent).toEqual([{ challenge: CHALLENGE, access: 'read', places: ['org-lake', 'org-hill'] }]));
  });

  it('asks for changes only when the person says so, in the workspaces they ticked, and in one at least', async () => {
    answers({ status: { places: [LAKE, { ...HILL, open: true }] } });
    show();
    await userEvent.click(await screen.findByRole('checkbox', { name: 'Lake Club' }));
    await userEvent.click(screen.getByRole('checkbox', { name: 'Hill Club' }));
    await press('Allow');
    expect(sent).toEqual([]);

    await userEvent.click(screen.getByRole('checkbox', { name: 'Hill Club' }));
    await userEvent.click(screen.getByRole('radio', { name: /Also make changes\. I confirm each one\./ }));
    await press('Allow');
    await waitFor(() => expect(sent).toEqual([{ challenge: CHALLENGE, access: 'change', places: ['org-hill'] }]));
  });

  it('lets Claude into ten workspaces at most', async () => {
    const club = (n: number) => ({ ...LAKE, id: `org-${n}`, name: `Club ${String(n).padStart(2, '0')}` });
    answers({ status: { places: Array.from({ length: 11 }, (_, i) => club(i + 1)) } });
    show();
    expect(await screen.findByRole('checkbox', { name: 'Club 11 Ten at most. To add it, leave another one out.' })).toBeDisabled();
    await userEvent.click(screen.getByRole('checkbox', { name: 'Club 01' }));
    await userEvent.click(screen.getByRole('checkbox', { name: 'Club 11' }));
    await press('Allow');
    await waitFor(() => expect(sent).toEqual([{ challenge: CHALLENGE, access: 'read', places: [2, 3, 4, 5, 6, 7, 8, 9, 10, 11].map((n) => `org-${n}`) }]));
  });

  it('says which workspace wants a sign-in with Google or Microsoft, and lets Claude into the others', async () => {
    answers({ status: { places: [LAKE, { ...HILL, open: true, ssoSignInNeeded: true }] } });
    show();
    expect(await screen.findByRole('checkbox', { name: 'Hill Club To add it, sign in again with Google or Microsoft.' })).toBeDisabled();
    await press('Allow');
    await waitFor(() => expect(sent).toEqual([{ challenge: CHALLENGE, access: 'read', places: ['org-lake'] }]));
  });

  it('offers no changes where they are switched off', async () => {
    answers({ status: { changes: false } });
    show();
    expect(await screen.findByText('It can only look things up, not change anything.')).toBeInTheDocument();
    expect(screen.queryByRole('radio', { name: /changes/ })).not.toBeInTheDocument();
  });

  it('goes back to Claude with nothing on Cancel, also when no workspace lets Claude in', async () => {
    answers({ status: { places: [HILL] } });
    show();
    expect(await screen.findByText(/None of your workspaces is open to Claude yet/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Allow' })).not.toBeInTheDocument();
    await press('Cancel');
    expect(leave.leaveFor).toHaveBeenCalledWith(BACK);
    expect(sent).toEqual([]);
  });

  it.each<[string, Answers]>([
    ['before anything is asked, when they signed in long ago', { status: { signInAgain: true } }],
    ['before anything is asked, when their only workspace wants Google or Microsoft', { status: { places: [{ ...LAKE, ssoSignInNeeded: true }, HILL] } }],
    ['when the server says so at Allow', { allow: () => refusal('sign_in_again') }],
    ['when the workspace wants Google or Microsoft', { allow: () => refusal('sso_required') }],
  ])('asks for a new sign-in, which comes back here: %s', async (_, answer) => {
    answers(answer);
    show();
    if (answer.allow) await press('Allow');
    // After Allow the form is gone, and the focus with it: somebody who does not see the page is taken to the next step.
    const next = await screen.findByRole('button', { name: 'Sign in again', description: /sign in/i });
    expect(document.activeElement === next).toBe(Boolean(answer.allow));
    await press('Sign in again');
    expect(await screen.findByText(`Sign-in page, then ${PAGE}`)).toBeInTheDocument();
    expect(getAuthToken()).toBeNull();
    expect(leave.leaveFor).not.toHaveBeenCalled();
  });

  it('says that it did not work, and can be pressed again', async () => {
    answers({ allow: () => HttpResponse.json({ error: 'No' }, { status: 500 }) });
    show();
    await press('Allow');
    expect(await screen.findByRole('alert')).toHaveTextContent('That did not work. Please try again.');
    expect(screen.getByRole('button', { name: 'Allow' })).toBeEnabled();
    expect(leave.leaveFor).not.toHaveBeenCalled();
  });

  it('says that Claude is not switched on, and offers nothing', async () => {
    answers({ status: 'not_open' });
    show();
    expect(await screen.findByText('Claude is not switched on here yet.')).toBeInTheDocument();
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
  });

  it.each([
    ['fr', 'Connecter Claude', 'Seulement chercher des informations', 'Autoriser'],
    ['de', 'Claude verbinden', 'Nur nachschlagen', 'Erlauben'],
  ])('speaks the person’s language (%s)', async (language, title, read, allow) => {
    localStorage.setItem('cadence.language', language);
    answers();
    show();
    expect(await screen.findByRole('heading', { name: title })).toBeInTheDocument();
    expect(await screen.findByRole('radio', { name: read })).toBeChecked();
    expect(screen.getByRole('button', { name: allow })).toBeInTheDocument();
  });
});

describe('without a challenge', () => {
  it('shows since when and for what Claude is connected, and disconnects it', async () => {
    let connected = true;
    server.use(
      http.get(`${BASE}/api/assistant`, () => HttpResponse.json({ open: true, ...STATUS, connections: connected ? [CONNECTION] : [] })),
      http.delete(`${BASE}/api/assistant`, () => { connected = false; return new HttpResponse(null, { status: 204 }); }),
    );
    show('/connect-claude');

    expect(await screen.findByRole('heading', { name: 'Claude is connected' })).toBeInTheDocument();
    expect(screen.getByText('Lake Club')).toBeInTheDocument();
    expect(screen.getByText('It looks things up, and makes changes that you confirm.')).toBeInTheDocument();
    expect(screen.getByText(/Since .*December.* 2026, until .*March.* 2027 at the latest\. Not used yet\./)).toBeInTheDocument();

    await press('Disconnect');
    expect(await screen.findByRole('heading', { name: 'Claude is not connected' })).toBeInTheDocument();
    expect(screen.queryByText('Lake Club')).not.toBeInTheDocument();
  });

  it('shows each workspace that was allowed with one press, also two of one name', async () => {
    const mistakes = vi.spyOn(console, 'error');
    answers({ status: { connections: [CONNECTION, CONNECTION, { ...CONNECTION, place: 'Hill Club' }] } });
    show('/connect-claude');
    expect(await screen.findAllByText('Lake Club')).toHaveLength(2);
    expect(screen.getByText('Hill Club')).toBeInTheDocument();
    expect(mistakes).not.toHaveBeenCalled();
    mistakes.mockRestore();
  });

  it('says that it only looks things up once changes are switched off for everybody', async () => {
    answers({ status: { changes: false, connections: [CONNECTION] } });
    show('/connect-claude');
    expect(await screen.findByText('It only looks things up.')).toBeInTheDocument();
  });
});
