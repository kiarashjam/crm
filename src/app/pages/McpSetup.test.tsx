// Settings › Claude: the switch that opens a workspace to people's own Claude. It shows only
// where the server lets people connect that way, says what closing does before it closes, and
// is there to read for someone who may not change the settings. The shared key stays below it,
// with a word beside the button that makes it on what it opens.

import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { http, HttpResponse } from 'msw';
import { server } from '@/test/mocks/server';
import { withQueries } from '@/test/queryWrapper';
import { PERMISSION, type Permission } from '@/app/api/organizations';

const org = vi.hoisted(() => ({ permissions: [] as string[] }));
vi.mock('@/app/contexts/OrgContext', () => ({
  useOrg: () => ({ currentOrg: { id: 'org-1', name: 'Lake Club', isOwner: false, role: 2, permissions: org.permissions } }),
}));

const { ClaudeSection } = await import('./McpSetup');

const BASE = 'http://api.test';
let open: boolean | null;
let mayOpen: boolean;
let hasMcpApiKey: boolean;
let asked: boolean;
let saved: unknown[];

beforeEach(() => {
  localStorage.clear();
  vi.stubEnv('VITE_API_URL', BASE);
  open = false;
  mayOpen = true;
  hasMcpApiKey = true;
  asked = false;
  saved = [];
  server.use(
    http.get(`${BASE}/api/webhook/organizations/org-1`, () => HttpResponse.json({ hasMcpApiKey })),
    // null: this server lets nobody connect that way.
    http.get(`${BASE}/api/assistant`, () => {
      asked = true;
      return open === null
        ? HttpResponse.json({ error: 'No', errorCode: 'AssistantDoor.not_open', errorType: 'not_open' }, { status: 403 })
        : HttpResponse.json({ open: true, mayOpen, places: [{ id: 'org-2', name: 'Hill Club', open: true, owner: 'kim@example.com' }, { id: 'org-1', name: 'Lake Club', open, owner: 'nora@example.com' }] });
    }),
    http.put(`${BASE}/api/organizations/org-1/claude`, async ({ request }) => {
      const body = await request.json() as { on: boolean };
      saved.push(body);
      open = body.on;
      return new HttpResponse(null, { status: 204 });
    }),
  );
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.unstubAllEnvs();
});

const show = (...permissions: Permission[]) => {
  org.permissions = permissions;
  render(withQueries(<MemoryRouter><ClaudeSection /></MemoryRouter>));
};
const theSwitch = () => screen.findByRole('switch', { name: 'Claude for the team' });

describe('Claude for the team', () => {
  it('starts off, and asks before it opens the workspace and before it closes it again', async () => {
    show(PERMISSION.ManageSettings);
    expect(await theSwitch()).not.toBeChecked();
    expect(screen.getByText(/better than the shared key below/)).toBeInTheDocument();

    const ask = vi.fn().mockReturnValueOnce(false).mockReturnValueOnce(true).mockReturnValueOnce(false).mockReturnValueOnce(true);
    vi.stubGlobal('confirm', ask);
    await userEvent.click(await theSwitch());
    // Another workspace can have the same name, and anybody can add somebody to theirs.
    expect(ask).toHaveBeenCalledWith(expect.stringMatching(/^Open “Lake Club” to Claude\? This workspace belongs to nora@example\.com\./));
    expect(saved).toEqual([]);
    await userEvent.click(await theSwitch());
    await waitFor(async () => expect(await theSwitch()).toBeChecked());

    await userEvent.click(await theSwitch());
    expect(ask).toHaveBeenLastCalledWith(expect.stringMatching(/is disconnected at once/));
    expect(saved).toEqual([{ on: true }]);
    await userEvent.click(await theSwitch());
    await waitFor(async () => expect(await theSwitch()).not.toBeChecked());
    expect(saved).toEqual([{ on: true }, { on: false }]);
  });

  it('is there for someone who does not run CadenceE only to close an open workspace, and says that it stays closed', async () => {
    [open, mayOpen] = [true, false];
    show(PERMISSION.ManageSettings);
    const ask = vi.fn().mockReturnValue(true);
    vi.stubGlobal('confirm', ask);

    await userEvent.click(await theSwitch());

    expect(ask).toHaveBeenCalledWith(expect.stringMatching(/Only the CadenceE team can open it again/));
    await waitFor(() => expect(screen.queryByRole('switch')).not.toBeInTheDocument());
    expect(saved).toEqual([{ on: false }]);
  });

  it.each([
    ['who does not run CadenceE', false, PERMISSION.ManageSettings],
    ['who may not change the settings', true, PERMISSION.EditRecords],
  ])('is not there for someone %s while the workspace is closed', async (_, runsIt, permission) => {
    mayOpen = runsIt;
    show(permission);
    expect(await screen.findByText('Create the key for Lake Club')).toBeInTheDocument();
    await waitFor(() => expect(asked).toBe(true));
    expect(screen.queryByRole('switch')).not.toBeInTheDocument();
  });

  it('cannot be changed without the settings permission', async () => {
    open = true;
    show(PERMISSION.EditRecords);
    expect(await theSwitch()).toBeDisabled();
  });

  it('is not there where the server lets nobody connect that way, and the key is as before', async () => {
    open = null;
    show(PERMISSION.ManageSettings);
    expect(await screen.findByText('Create the key for Lake Club')).toBeInTheDocument();
    await waitFor(() => expect(asked).toBe(true));
    expect(screen.queryByRole('switch')).not.toBeInTheDocument();
  });
});

describe('the shared key', () => {
  it.each([
    ['Generate API key', false],
    ['Make a new key', true],
  ])('says beside “%s” what whoever has it reads, and for how long', async (button, there) => {
    hasMcpApiKey = there;
    show(PERMISSION.ManageSettings);
    expect(await screen.findByRole('button', { name: button })).toBeInTheDocument();
    expect(screen.getByText(/reads the workspace as its owner does, including private deals they may not open themselves\. The key works until you make a new one/)).toBeInTheDocument();
  });
});
