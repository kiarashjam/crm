// The invitations on the team page. The newest one to an address is the one that counts: the
// server ends the others to it, and the ones to a member who is removed, so the page shows
// none of them any longer. One that is open can be taken back, which the page asks about first.
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { withQueries } from '@/test/queryWrapper';
import type { InviteDto, Organization, OrgMemberDto } from '@/app/api/organizations';

const api = {
  getOrgMembers: vi.fn(), listPendingInvitesForOrg: vi.fn(), listPendingJoinRequestsForOrg: vi.fn(), getPermissionSets: vi.fn(),
  createInvite: vi.fn(), resendInvite: vi.fn(), withdrawInvite: vi.fn(), removeMember: vi.fn(),
};
vi.mock('@/app/api/organizations', async () => {
  const actual = await vi.importActual<typeof import('@/app/api/organizations')>('@/app/api/organizations');
  return { ...actual, ...api };
});
const ctx = {
  currentOrgId: 'org-1',
  currentOrg: { id: 'org-1', name: 'Pavillon 46', ownerUserId: 'u-olga', isOwner: true, role: 0 } as Organization,
};
vi.mock('@/app/contexts/OrgContext', () => ({ useOrg: () => ctx, useOrgOptional: () => ctx }));
vi.mock('@/app/components/AppHeader', () => ({ default: () => null }));

const toast = { success: vi.fn(), error: vi.fn() };
vi.mock('sonner', () => ({ toast }));

const Team = (await import('./Team')).default;

const invite = (id: string, email: string): InviteDto => ({
  id, organizationId: 'org-1', organizationName: 'Pavillon 46', email, createdAtUtc: '2026-12-01T08:00:00Z', expiresAtUtc: '2026-12-08T08:00:00Z',
});
const MEMBERS: OrgMemberDto[] = [
  { userId: 'u-olga', name: 'Olga Owner', email: 'olga@club.ch', role: 0 },
  { userId: 'u-rene', name: 'René Rep', email: 'rene@club.ch', role: 1 },
];

const show = () => render(withQueries(<MemoryRouter><Team /></MemoryRouter>));
/** The addresses in the list of open invitations; none when the page shows no such list. */
const invited = () => {
  const list = screen.queryByRole('heading', { name: /Pending Invitations/ })?.closest('section');
  return list ? within(list as HTMLElement).queryAllByText(/@/).map((e) => e.textContent) : [];
};
/** The button beside this address. */
const button = (name: string, email: string) => {
  const list = screen.getByRole('heading', { name: /Pending Invitations/ }).closest('section') as HTMLElement;
  const all = within(list).getAllByRole('button', { name });
  return all[invited().indexOf(email)]!;
};

beforeEach(() => {
  for (const fn of [...Object.values(api), toast.success, toast.error]) fn.mockReset();
  api.getOrgMembers.mockResolvedValue(MEMBERS);
  api.listPendingInvitesForOrg.mockResolvedValue([invite('i-anna', 'anna@example.ch'), invite('i-beat', 'beat@example.ch')]);
  api.listPendingJoinRequestsForOrg.mockResolvedValue([]);
  api.getPermissionSets.mockResolvedValue(null);
});

describe('taking an invitation back', () => {
  it('asks first, and then the invitation is gone from the list', async () => {
    api.withdrawInvite.mockResolvedValue(undefined);
    show();
    await waitFor(() => expect(invited()).toEqual(['anna@example.ch', 'beat@example.ch']));

    await userEvent.click(button('Withdraw', 'beat@example.ch'));
    const question = await screen.findByRole('alertdialog', { name: 'Withdraw this invitation?' });
    expect(within(question).getByText('beat@example.ch')).toBeInTheDocument();
    await userEvent.click(within(question).getByRole('button', { name: 'Cancel' }));
    expect(api.withdrawInvite).not.toHaveBeenCalled();
    expect(invited()).toHaveLength(2);

    await userEvent.click(button('Withdraw', 'beat@example.ch'));
    await userEvent.click(await screen.findByRole('button', { name: 'Withdraw invitation' }));

    await waitFor(() => expect(invited()).toEqual(['anna@example.ch']));
    expect(api.withdrawInvite.mock.calls).toEqual([['i-beat']]);
    expect(toast.success).toHaveBeenCalledWith('Withdrew the invitation to beat@example.ch');
  });

  it('says why when the server refuses, and leaves the invitation in the list', async () => {
    api.withdrawInvite.mockRejectedValue(new Error('The invite has already been accepted'));
    show();
    await waitFor(() => expect(invited()).toHaveLength(2));

    await userEvent.click(button('Withdraw', 'anna@example.ch'));
    await userEvent.click(await screen.findByRole('button', { name: 'Withdraw invitation' }));

    await waitFor(() => expect(toast.error).toHaveBeenCalledWith('The invite has already been accepted'));
    expect(invited()).toEqual(['anna@example.ch', 'beat@example.ch']);
  });
});

describe('the newest invitation to an address', () => {
  it('takes the place of the one sent before', async () => {
    api.createInvite.mockResolvedValue(invite('i-new', 'Beat@example.ch'));
    show();
    await waitFor(() => expect(invited()).toHaveLength(2));

    await userEvent.click(screen.getByRole('button', { name: 'Invite members' }));
    await userEvent.type(await screen.findByLabelText('Email Addresses'), 'beat@example.ch');
    await userEvent.click(screen.getByRole('button', { name: 'Send 1 Invitation' }));

    await waitFor(() => expect(invited()).toEqual(['Beat@example.ch', 'anna@example.ch']));
  });

  it('is the one that was sent again', async () => {
    api.listPendingInvitesForOrg.mockResolvedValue([invite('i-1', 'beat@example.ch'), invite('i-anna', 'anna@example.ch'), invite('i-2', 'beat@example.ch')]);
    api.resendInvite.mockResolvedValue(invite('i-1', 'beat@example.ch'));
    show();
    await waitFor(() => expect(invited()).toHaveLength(3));

    await userEvent.click(button('Resend email', 'beat@example.ch'));

    await waitFor(() => expect(invited()).toEqual(['beat@example.ch', 'anna@example.ch']));
  });
});

it('shows no invitation of a member who has been removed', async () => {
  api.listPendingInvitesForOrg.mockResolvedValue([invite('i-anna', 'anna@example.ch'), invite('i-rene', 'rene@club.ch')]);
  api.removeMember.mockResolvedValue({ handedOverToUserId: 'u-olga', handedOverToName: 'Olga Owner', leads: 0, deals: 0, tasks: 0 });
  show();
  await waitFor(() => expect(invited()).toHaveLength(2));

  await userEvent.click(screen.getByRole('heading', { name: 'René Rep' }));
  await userEvent.click(await screen.findByRole('button', { name: 'Remove from Team' }));
  await userEvent.click(await screen.findByRole('button', { name: 'Remove member' }));

  await waitFor(() => expect(invited()).toEqual(['anna@example.ch']));
  expect(api.removeMember.mock.calls).toEqual([['org-1', 'u-rene', undefined]]);
});
