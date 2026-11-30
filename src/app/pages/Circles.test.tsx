// The clubs within the club: one card per interest with its figures, under family headings when
// the field has them; how many members have no interest recorded, linked to the Members list
// filtered to them; a pointer to Settings without an Interests field; and a circle's drawer with
// its members and events, whose "Invite to an event" and "Email this group" are offered only to
// those who may act, and hand the circle to those flows as their audience.

import { beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import type { CircleDetail, Circles as CirclesData } from '@/app/api/circles';
import type { ClubEvent } from '@/app/api/events';
import { ORG_ROLE, PERMISSION, type Permission } from '@/app/api/organizations';
import { withQueries } from '@/test/queryWrapper';

vi.mock('@/app/components/AppHeader', () => ({ default: () => null }));
vi.mock('@/app/hooks/useMotionPreference', () => ({ useMotionPreference: () => true }));

const org = vi.hoisted(() => ({ current: null as null | Record<string, unknown> }));
vi.mock('@/app/contexts/OrgContext', () => ({ useOrgOptional: () => org.current, useOrg: () => org.current }));

/** Signed in to the club holding these permissions; with none that change anything, read-only. */
const as = (permissions: Permission[], readOnly = false) => {
  org.current = {
    isReadOnly: readOnly,
    currentOrgId: 'org-1',
    organizations: [],
    hasFetched: true,
    currentOrg: {
      id: 'org-1', name: 'Pavillon 46', ownerUserId: 'u-owner', isOwner: false,
      role: readOnly ? ORG_ROLE.Viewer : ORG_ROLE.Member, permissions,
    },
  };
};

const api = vi.hoisted(() => ({ circles: vi.fn(), circle: vi.fn(), events: vi.fn() }));
vi.mock('@/app/api/circles', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@/app/api/circles')>()),
  getCircles: (...a: unknown[]) => api.circles(...a),
  getCircle: (...a: unknown[]) => api.circle(...a),
}));
vi.mock('@/app/api/events', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@/app/api/events')>()),
  getEvents: (...a: unknown[]) => api.events(...a),
}));

const Circles = (await import('./Circles')).default;

const day = 86_400_000;

const UNGROUPED: CirclesData = {
  fieldKey: 'interests', fieldLabel: 'Interests', fieldFound: true, currentMembers: 9, withoutInterest: 1,
  circles: [
    { name: 'Wine', family: null, members: 6, newThisMonth: 2, engaged: 3, eventsHeld: 4 },
    { name: 'Golf', family: null, members: 3, newThisMonth: 0, engaged: 3, eventsHeld: 1 },
    { name: 'Sailing', family: null, members: 0, newThisMonth: 0, engaged: 0, eventsHeld: 0 },
  ],
};

const GROUPED: CirclesData = {
  ...UNGROUPED,
  circles: [
    { name: 'Wine', family: 'Lifestyle', members: 6, newThisMonth: 2, engaged: 3, eventsHeld: 4 },
    { name: 'Golf', family: 'Sport & Wellness', members: 3, newThisMonth: 0, engaged: 3, eventsHeld: 1 },
    { name: 'Philately', family: null, members: 2, newThisMonth: 0, engaged: 0, eventsHeld: 0 },
    { name: 'Fine dining', family: 'Lifestyle', members: 1, newThisMonth: 1, engaged: 0, eventsHeld: 0 },
  ],
};

const WINE: CircleDetail = {
  fieldKey: 'interests', fieldLabel: 'Interests', name: 'Wine', family: 'Lifestyle', newThisMonth: 2, engaged: 1,
  members: [
    { id: 'm1', name: 'Bruno Amsler', tier: 'Silver', status: 'Active', lastVisitAtUtc: null, eventsAttended: 0 },
    { id: 'm2', name: 'Anna Zeller', tier: 'Platinum', status: 'Active', lastVisitAtUtc: '2026-11-27T18:00:00Z', eventsAttended: 2 },
  ],
  events: [
    { eventId: 'ev-9', title: 'Autumn tasting', startAtUtc: '2026-11-10T18:00:00Z', status: 'Completed', invited: 12, coming: 8, attended: 7 },
  ],
};

const event = (id: string, name: string, inDays: number, status: ClubEvent['status'] = 'Published'): ClubEvent => ({
  id, name, startAtUtc: new Date(Date.now() + inDays * day).toISOString(), endAtUtc: new Date(Date.now() + inDays * day + 3 * 3_600_000).toISOString(),
  capacity: 20, registeredCount: 0, waitlistCount: 0, memberPrice: 0, guestPrice: 0, visibility: 'MembersAndGuests', status, coverEmoji: '🍷',
});

/** Where the app went: a page that shows its own address. */
function Address() {
  const location = useLocation();
  return <p data-testid="address">{location.pathname}{location.search}</p>;
}

const show = (at = '/circles') => render(withQueries(
  <MemoryRouter initialEntries={[at]}>
    <Routes>
      <Route path="/circles" element={<Circles />} />
      <Route path="*" element={<Address />} />
    </Routes>
  </MemoryRouter>,
));

beforeEach(() => {
  localStorage.clear();
  as([PERMISSION.ClubMembers, PERMISSION.ManageSettings]);
  api.circles.mockReset().mockResolvedValue(UNGROUPED);
  api.circle.mockReset().mockResolvedValue(WINE);
  api.events.mockReset().mockResolvedValue([
    event('ev-2', 'Harvest dinner', 12),
    event('ev-1', 'Wine down Wednesday', 3),
    event('ev-past', 'Last tasting', -5),
    event('ev-draft', 'Gala in planning', 20, 'Draft'),
  ]);
});

const card = (name: string) => screen.findByRole('button', { name: new RegExp(`^${name}\\b`) });

describe('the clubs within the club', () => {
  it('shows a card per interest, largest first, with its figures, and who has no interest recorded yet', async () => {
    show();
    expect(screen.getByText(/Members who share an interest: the clubs within your club\. Invite a whole group to an event in one click\./)).toBeInTheDocument();
    const wine = await card('Wine');
    expect(wine).toHaveTextContent('6 members');
    expect(wine).toHaveTextContent('New this month2');
    expect(wine).toHaveTextContent('Engaged50%');
    expect(wine).toHaveTextContent('Events held4');
    expect(await card('Sailing')).toHaveTextContent('Engaged—');
    const cards = within(screen.getByRole('region', { name: 'Circles' })).getAllByRole('button');
    expect(cards.map((c) => c.textContent?.split(/\d/)[0])).toEqual(['Wine', 'Golf', 'Sailing']);
    // No families yet: no headings over the cards.
    expect(screen.queryByRole('heading', { level: 2 })).toBeNull();

    const note = screen.getByRole('note');
    expect(note).toHaveTextContent('1 member has no interests recorded yet.');
    expect(within(note).getByRole('link', { name: 'See who on the Members list' }))
      .toHaveAttribute('href', '/members?status=Active&field=interests%3Aempty');
  });

  it('groups the circles under their families, those in none last', async () => {
    api.circles.mockResolvedValue(GROUPED);
    show();
    await card('Wine');
    expect(screen.getAllByRole('heading', { level: 2 }).map((h) => h.textContent)).toEqual(['Lifestyle', 'Sport & Wellness', 'Other interests']);
    const lifestyle = screen.getByRole('region', { name: 'Lifestyle' });
    expect(within(lifestyle).getAllByRole('button').map((c) => c.textContent?.split(/\d/)[0])).toEqual(['Wine', 'Fine dining']);
    expect(within(screen.getByRole('region', { name: 'Other interests' })).getByRole('button', { name: /^Philately/ })).toBeInTheDocument();
  });

  it('without an Interests field, says how to set one up, and points to Settings for whoever may', async () => {
    api.circles.mockResolvedValue({ ...UNGROUPED, fieldLabel: null, fieldFound: false, withoutInterest: 9, circles: [] });
    show();
    const empty = await screen.findByRole('status', { name: 'No member interests yet' });
    expect(within(empty).getByRole('link', { name: 'Set up member interests' })).toHaveAttribute('href', '/settings?tab=customFields');
    expect(screen.queryByRole('note')).toBeNull();
  });

  it('without the field, tells a read-only member who can add it, and offers no link to change settings', async () => {
    as([PERMISSION.SeeAllDeals], true);
    api.circles.mockResolvedValue({ ...UNGROUPED, fieldLabel: null, fieldFound: false, circles: [] });
    show();
    const empty = await screen.findByRole('status', { name: 'No member interests yet' });
    expect(empty).toHaveTextContent('Someone who manages your workspace settings can add it.');
    expect(within(empty).queryByRole('link')).toBeNull();
  });

  it('opens a circle with its members and the events held for it', async () => {
    show();
    const user = userEvent.setup();
    await user.click(await card('Wine'));
    const drawer = await screen.findByRole('dialog');
    expect(api.circle).toHaveBeenCalledWith('Wine', 'interests', expect.anything());
    expect(await within(drawer).findByRole('heading', { name: 'Wine' })).toBeInTheDocument();
    expect(drawer).toHaveTextContent('Lifestyle · 2 members · 2 new this month · 50% engaged');
    const people = within(within(drawer).getByRole('list', { name: 'Members of the circle' })).getAllByRole('listitem');
    expect(people).toHaveLength(2);
    expect(within(people[0]!).getByRole('link', { name: 'Bruno Amsler' })).toHaveAttribute('href', '/members/m1');
    expect(people[0]).toHaveTextContent('Silver · no visit recorded · 0 events in the last 6 months');
    expect(people[1]).toHaveTextContent('2 events in the last 6 months');
    const events = within(within(drawer).getByRole('list', { name: 'Events held for the circle' })).getAllByRole('listitem');
    expect(within(events[0]!).getByRole('link', { name: 'Autumn tasting' })).toHaveAttribute('href', '/events/ev-9');
    expect(events[0]).toHaveTextContent('Invited 12 · Coming 8 · Came 7');
  });

  it('opens straight from the address, as a link to a circle does', async () => {
    show('/circles?circle=Wine');
    const drawer = await screen.findByRole('dialog');
    expect(await within(drawer).findByRole('list', { name: 'Members of the circle' })).toBeInTheDocument();
    expect(api.circle).toHaveBeenCalledWith('Wine', 'interests', expect.anything());
  });

  it('emails the group through the campaign composer, with the circle as its audience', async () => {
    show('/circles?circle=Wine');
    const drawer = await screen.findByRole('dialog');
    const user = userEvent.setup();
    await user.click(await within(drawer).findByRole('link', { name: /Email this group/ }));
    expect(screen.getByTestId('address')).toHaveTextContent('/campaigns?audienceField=interests%3Aany%3AWine');
  });

  it('invites the group to an event that is still to come, through its own invitation, with the circle as its audience', async () => {
    show('/circles?circle=Wine');
    const user = userEvent.setup();
    await user.click(await within(await screen.findByRole('dialog')).findByRole('button', { name: /Invite to an event/ }));
    const chooser = await screen.findByRole('dialog', { name: 'Invite the Wine circle to an event' });
    const list = await within(chooser).findByRole('list', { name: 'Events coming up' });
    // Published events still to come, soonest first: not one that is over, nor a draft.
    expect(within(list).getAllByRole('link').map((l) => l.textContent)).toEqual([
      expect.stringContaining('Wine down Wednesday'), expect.stringContaining('Harvest dinner'),
    ]);
    await user.click(within(list).getByRole('link', { name: /Wine down Wednesday/ }));
    expect(screen.getByTestId('address')).toHaveTextContent('/events/ev-1?audienceField=interests%3Aany%3AWine');
  });

  it('offers a read-only member the circle to look at, and neither action', async () => {
    as([PERMISSION.SeeAllDeals], true);
    show('/circles?circle=Wine');
    const drawer = await screen.findByRole('dialog');
    expect(await within(drawer).findByRole('list', { name: 'Members of the circle' })).toBeInTheDocument();
    expect(within(drawer).queryByRole('button', { name: /Invite to an event/ })).toBeNull();
    expect(within(drawer).queryByRole('link', { name: /Email this group/ })).toBeNull();
  });

  it('offers the actions to nobody without the right to manage members, the front desk included', async () => {
    as([PERMISSION.FrontDesk]);
    show('/circles?circle=Wine');
    const drawer = await screen.findByRole('dialog');
    expect(await within(drawer).findByRole('list', { name: 'Members of the circle' })).toBeInTheDocument();
    expect(within(drawer).queryByRole('button', { name: /Invite to an event/ })).toBeNull();
  });

  it('says when the circles did not load, with a way to try again', async () => {
    api.circles.mockRejectedValueOnce(new Error('The server is not answering.'));
    show();
    const user = userEvent.setup();
    await user.click(await screen.findByRole('button', { name: /Try again|Retry/ }));
    expect(await card('Wine')).toBeInTheDocument();
  });
});
