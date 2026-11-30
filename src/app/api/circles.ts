// Clubs within the club: members who share an interest. Each option of the members'
// "Interests" field (a multiselect) is a circle: its current members, who joined it in the last
// 30 days, who visited or came to an event in the last 90, and the events whose invitations went
// to it. The server works it all out (ClubCircleService); this reads it, and in demo mode serves
// circles drawn from the demo club's own members and events, so the links on the page lead somewhere.
//
// Mirrors CirclesDto / CircleDetailDto in backend/src/ACI.Application/Services/ClubCircles.cs.

import { apiWithFallback, authFetchJson, type RequestOptions } from './apiClient';

/** The member field circles are of unless another is named. */
export const INTERESTS_FIELD = 'interests';

export interface Circle {
  /** The option, as the field writes it ("Wine"). */
  name: string;
  /** The group of options it belongs to ("Lifestyle"); null while the field has none. */
  family: string | null;
  /** Current members (active, not erased) who hold it. */
  members: number;
  /** Of those, the ones who chose it in the last 30 days, or joined the club in that time. */
  newThisMonth: number;
  /** Of those, the ones who visited or were checked in at an event in the last 90 days. */
  engaged: number;
  /** Events (not cancelled) one of whose invitation rounds was for this circle. */
  eventsHeld: number;
}

export interface Circles {
  fieldKey: string;
  /** The field's name as Settings shows it; null when the workspace has no such field. */
  fieldLabel: string | null;
  fieldFound: boolean;
  /** The club's current members: active and not erased. */
  currentMembers: number;
  /** Of those, the ones with no option of the field recorded yet. */
  withoutInterest: number;
  /** Largest first. */
  circles: Circle[];
}

export interface CircleMember {
  id: string;
  name: string;
  tier: string;
  status: string;
  lastVisitAtUtc: string | null;
  /** Events they were checked in at that started in the last 6 months. */
  eventsAttended: number;
}

export interface CircleEvent {
  eventId: string;
  title: string;
  startAtUtc: string;
  status: string;
  /** Members invited by the event's rounds for this circle. */
  invited: number;
  /** Of those, the ones who have or had a seat. */
  coming: number;
  /** Of those, the ones checked in at the door. */
  attended: number;
}

export interface CircleDetail {
  fieldKey: string;
  fieldLabel: string;
  name: string;
  family: string | null;
  newThisMonth: number;
  engaged: number;
  /** Its current members, by name. */
  members: CircleMember[];
  /** The events held for it, newest first. */
  events: CircleEvent[];
}

/** The audience condition that chooses a circle's members, as the Members list writes it: "interests:any:Wine". */
export function circleCondition(fieldKey: string, option: string): string {
  return `${fieldKey}:any:${option}`;
}

/** Engaged members as a share of the circle, in whole percent; null for a circle with nobody in it. */
export function engagedShare(circle: Pick<Circle, 'members' | 'engaged'>): number | null {
  return circle.members > 0 ? Math.round((circle.engaged / circle.members) * 100) : null;
}

const fieldQuery = (field?: string) => (field && field !== INTERESTS_FIELD ? `field=${encodeURIComponent(field)}` : '');

export async function getCircles(field?: string, req?: RequestOptions): Promise<Circles> {
  return apiWithFallback(
    () => {
      const query = fieldQuery(field);
      return authFetchJson<Circles>(`/api/circles${query ? `?${query}` : ''}`, { signal: req?.signal });
    },
    async () => demoCircles(),
  );
}

export async function getCircle(option: string, field?: string, req?: RequestOptions): Promise<CircleDetail> {
  return apiWithFallback(
    () => {
      const query = [`option=${encodeURIComponent(option)}`, fieldQuery(field)].filter(Boolean).join('&');
      return authFetchJson<CircleDetail>(`/api/circles/detail?${query}`, { signal: req?.signal });
    },
    async () => demoCircle(option),
  );
}

// ── demo ─────────────────────────────────────────────────────────────────────
//
// The demo club's own people (api/members' seed) and events (api/events' seed), with the
// interests a club like Pavillon 46 records, grouped as its membership team groups them.

const day = 86_400_000;
const ago = (days: number) => new Date(Date.now() - days * day).toISOString();

const DEMO_FAMILIES: { family: string; options: string[] }[] = [
  { family: 'Sport & Wellness', options: ['Golf', 'Tennis and padel', 'Wellness and spa', 'Sailing and boating', 'Skiing and mountain sports'] },
  { family: 'Lifestyle', options: ['Wine', 'Fine dining', 'Cigars and spirits', 'Art and collecting', 'Fine watchmaking'] },
  { family: 'Culture & Travel', options: ['Classical music and opera', 'Luxury travel', 'Family activities'] },
  { family: 'Business & Engagement', options: ['Networking and business', 'Philanthropy', 'Talks and conferences'] },
];

interface DemoPerson { id: string; name: string; tier: string; lastVisitDays: number | null; eventsAttended: number; interests: string[]; newIn?: string[] }

// Jordan Patel, the fourth active member, has no interests recorded yet.
const DEMO_PEOPLE: DemoPerson[] = [
  {
    id: 'mem-seed-1', name: 'Amelia Hartwell', tier: 'Platinum', lastVisitDays: 2, eventsAttended: 3,
    interests: ['Wine', 'Fine dining', 'Golf', 'Art and collecting', 'Wellness and spa', 'Philanthropy'],
  },
  {
    id: 'mem-seed-2', name: 'Daniel Okafor', tier: 'Gold', lastVisitDays: 12, eventsAttended: 2,
    interests: ['Wine', 'Fine dining', 'Cigars and spirits', 'Tennis and padel', 'Networking and business'], newIn: ['Cigars and spirits'],
  },
  {
    id: 'mem-seed-3', name: 'Priya Raman', tier: 'Silver', lastVisitDays: 130, eventsAttended: 0,
    interests: ['Wellness and spa', 'Classical music and opera', 'Art and collecting', 'Networking and business'], newIn: ['Classical music and opera'],
  },
];

// The demo events' own dates (api/events' seed): three coming up, the cigar night last week.
const at = (days: number, hours: number) => new Date(Date.now() + days * day + hours * 3_600_000).toISOString();
const DEMO_EVENTS: (CircleEvent & { for: string[] })[] = [
  { eventId: 'evt-seed-1', title: 'Wine Down Wednesday', startAtUtc: at(3, 19), status: 'Published', invited: 2, coming: 2, attended: 0, for: ['Wine'] },
  { eventId: 'evt-seed-2', title: 'Chef Series: Tokyo Nights', startAtUtc: at(9, 20), status: 'Published', invited: 2, coming: 1, attended: 0, for: ['Fine dining'] },
  { eventId: 'evt-seed-3', title: 'Rooftop Yoga & Mimosas', startAtUtc: at(6, 9), status: 'Published', invited: 2, coming: 1, attended: 0, for: ['Wellness and spa'] },
  { eventId: 'evt-seed-5', title: 'Cigar & Single Malt Night', startAtUtc: at(-6, 20), status: 'Completed', invited: 1, coming: 1, attended: 1, for: ['Cigars and spirits'] },
];

const familyOf = (option: string) => DEMO_FAMILIES.find((f) => f.options.includes(option))?.family ?? null;
const holders = (option: string) => DEMO_PEOPLE.filter((p) => p.interests.includes(option));
const isEngaged = (p: DemoPerson) => p.lastVisitDays !== null && p.lastVisitDays <= 90;
const lastName = (name: string) => name.slice(name.lastIndexOf(' ') + 1);

function demoCircles(): Circles {
  const circles = DEMO_FAMILIES.flatMap((f) => f.options).map((option): Circle => {
    const people = holders(option);
    return {
      name: option,
      family: familyOf(option),
      members: people.length,
      newThisMonth: people.filter((p) => p.newIn?.includes(option)).length,
      engaged: people.filter(isEngaged).length,
      eventsHeld: DEMO_EVENTS.filter((e) => e.for.includes(option)).length,
    };
  });
  return {
    fieldKey: INTERESTS_FIELD,
    fieldLabel: 'Interests',
    fieldFound: true,
    currentMembers: DEMO_PEOPLE.length + 1,
    withoutInterest: 1,
    circles: circles.map((c, i) => ({ c, i })).sort((a, b) => b.c.members - a.c.members || a.i - b.i).map(({ c }) => c),
  };
}

function demoCircle(option: string): CircleDetail {
  const name = DEMO_FAMILIES.flatMap((f) => f.options).find((o) => o.toLowerCase() === option.trim().toLowerCase());
  if (!name) throw new Error('There is no such circle: the field has no option of that name.');
  const people = holders(name);
  return {
    fieldKey: INTERESTS_FIELD,
    fieldLabel: 'Interests',
    name,
    family: familyOf(name),
    newThisMonth: people.filter((p) => p.newIn?.includes(name)).length,
    engaged: people.filter(isEngaged).length,
    members: people
      .map((p) => ({
        id: p.id, name: p.name, tier: p.tier, status: 'Active',
        lastVisitAtUtc: p.lastVisitDays === null ? null : ago(p.lastVisitDays), eventsAttended: p.eventsAttended,
      }))
      .sort((a, b) => lastName(a.name).localeCompare(lastName(b.name))),
    events: DEMO_EVENTS.filter((e) => e.for.includes(name))
      .map(({ for: _for, ...event }) => event)
      .sort((a, b) => Date.parse(b.startAtUtc) - Date.parse(a.startAtUtc)),
  };
}
