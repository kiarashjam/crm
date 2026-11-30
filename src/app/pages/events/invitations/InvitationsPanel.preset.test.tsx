// An audience handed to an event's invitations from elsewhere (a circle's "Invite to an event"):
// "Invite members" opens with it for whoever may invite, while the event can still be invited
// to; anyone else, or an event that is over, gets no dialog; and the page is told it was taken.

import { beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import type { ClubEvent } from '@/app/api/events';
import type { MemberAudience } from '@/app/api/memberAudience';
import { ORG_ROLE, PERMISSION, type Permission } from '@/app/api/organizations';
import { withQueries } from '@/test/queryWrapper';

const toast = vi.hoisted(() => ({ success: vi.fn(), error: vi.fn(), warning: vi.fn() }));
vi.mock('sonner', () => ({ toast }));

const demo = vi.hoisted(() => ({ on: false }));
vi.mock('@/app/api/apiClient', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@/app/api/apiClient')>()),
  servesDemoData: () => demo.on,
}));

const org = vi.hoisted(() => ({ current: null as null | Record<string, unknown> }));
vi.mock('@/app/contexts/OrgContext', () => ({ useOrgOptional: () => org.current, useOrg: () => org.current }));
const as = (permissions: Permission[], readOnly = false) => {
  org.current = {
    isReadOnly: readOnly, currentOrgId: 'org-1', organizations: [], hasFetched: true,
    currentOrg: { id: 'org-1', name: 'Pavillon 46', ownerUserId: 'u-owner', isOwner: false, role: readOnly ? ORG_ROLE.Viewer : ORG_ROLE.Member, permissions },
  };
};

const api = vi.hoisted(() => ({ list: vi.fn(), expected: vi.fn(), setup: vi.fn(), audience: vi.fn() }));
vi.mock('@/app/api/eventInvitations', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@/app/api/eventInvitations')>()),
  getEventInvitations: (...a: unknown[]) => api.list(...a),
  getExpectedAttendance: (...a: unknown[]) => api.expected(...a),
  getInvitationSetup: (...a: unknown[]) => api.setup(...a),
  getInvitationAudience: (...a: unknown[]) => api.audience(...a),
  previewInvitation: async () => { throw new Error('not needed'); },
}));
// What the audience filters read around them; empty is enough here.
vi.mock('@/app/api/catalog', async (o) => ({ ...(await o<typeof import('@/app/api/catalog')>()), getCatalog: async () => [] }));
vi.mock('@/app/api/events', async (o) => ({ ...(await o<typeof import('@/app/api/events')>()), getEvents: async () => [] }));
vi.mock('@/app/api/customFields', async (o) => ({ ...(await o<typeof import('@/app/api/customFields')>()), getFieldDefinitions: async () => [] }));
vi.mock('@/app/api/savedViews', async (o) => ({ ...(await o<typeof import('@/app/api/savedViews')>()), getSavedViews: async () => [] }));

const { InvitationsPanel } = await import('./InvitationsPanel');

const day = 86_400_000;
const EVENT: ClubEvent = {
  id: 'ev-1', name: 'Wine night', startAtUtc: new Date(Date.now() + 7 * day).toISOString(), endAtUtc: new Date(Date.now() + 7 * day + 3 * 3_600_000).toISOString(),
  capacity: 20, registeredCount: 0, waitlistCount: 0, memberPrice: 40, guestPrice: 60, visibility: 'MembersAndGuests', status: 'Published', coverEmoji: '🍷',
};

const AUDIENCE: MemberAudience = {
  purpose: 'marketing', chosen: 6, matching: 6, withAddress: 6, agreed: 5, willReceive: 5, suppressed: 0, doNotContact: 0,
  statusExcluded: 0, erased: 0, noEmail: 0, noConsent: 1, alreadyRegistered: 0, alreadyInvited: 0, duplicates: 0, recipients: [], leftOut: [],
};

const WINE = { statuses: ['Active'], fields: ['interests:any:Wine'] };

const show = (event: ClubEvent, used: () => void) =>
  render(withQueries(<MemoryRouter><InvitationsPanel event={event} preset={WINE} onPresetUsed={used} /></MemoryRouter>));

beforeEach(() => {
  demo.on = false;
  as([PERMISSION.ClubMembers]);
  toast.warning.mockReset();
  api.list.mockReset().mockResolvedValue({
    open: true, invitations: [],
    counts: { invited: 0, coming: 0, waitlist: 0, declined: 0, noAnswer: 0, cancelled: 0, came: 0, noShow: 0, reminded: 0, canRemind: 0 },
  });
  api.expected.mockReset().mockResolvedValue({ expected: 0, seats: 0, members: 0, membersWithHistory: 0, guests: 0, checkedIn: 0, clubRate: 0.9, clubHasHistory: false });
  api.setup.mockReset().mockResolvedValue({
    defaults: { en: { subject: 'S', body: '{{replyLink}}' }, de: { subject: 'S', body: '{{replyLink}}' }, fr: { subject: 'S', body: '{{replyLink}}' } },
    fields: ['replyLink'], fromName: 'Pavillon 46', replyTo: null, timeZone: 'Europe/Zurich', maxRecipients: 2000,
  });
  api.audience.mockReset().mockResolvedValue(AUDIENCE);
});

describe('an audience handed to an event’s invitations', () => {
  it('opens "Invite members" with it, and counts who it reaches, for whoever manages members', async () => {
    const used = vi.fn();
    show(EVENT, used);
    expect(await screen.findByRole('dialog', { name: 'Invite members to Wine night' })).toBeInTheDocument();
    await waitFor(() => expect(api.audience).toHaveBeenLastCalledWith('ev-1', WINE, expect.anything()));
    expect(api.audience).not.toHaveBeenCalledWith('ev-1', { statuses: ['Active'] }, expect.anything());
    expect(used).toHaveBeenCalledTimes(1);
  });

  it.each([
    ['a read-only member', () => as([PERMISSION.SeeAllDeals], true)],
    ['the front desk', () => as([PERMISSION.FrontDesk])],
  ])('opens nothing for %s, and still lets the page drop it', async (_who, signIn) => {
    signIn();
    const used = vi.fn();
    show(EVENT, used);
    await waitFor(() => expect(used).toHaveBeenCalledTimes(1));
    expect(await screen.findByText(/Nobody has been invited yet/)).toBeInTheDocument();
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(api.audience).not.toHaveBeenCalled();
  });

  it('says an event that has started can no longer be invited to, and opens nothing', async () => {
    const used = vi.fn();
    show({ ...EVENT, startAtUtc: new Date(Date.now() - day).toISOString() }, used);
    await waitFor(() => expect(toast.warning).toHaveBeenCalledWith('Members can be invited to a published event that has not started.'));
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(used).toHaveBeenCalledTimes(1);
  });

  it('in demo mode says there is no server to invite from, and opens nothing', async () => {
    demo.on = true;
    const used = vi.fn();
    show(EVENT, used);
    await waitFor(() => expect(toast.warning).toHaveBeenCalledWith(expect.stringMatching(/needs a connected server/)));
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(used).toHaveBeenCalledTimes(1);
  });
});
