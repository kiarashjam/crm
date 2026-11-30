// The club's members, money and communications, as cached queries keyed by workspace.
//
// The club pages each read their lists once on mount and kept them in local state: a
// failed read left a list empty, which looks exactly like having nothing (no charges, no
// cards), and a payment taken on one page left another showing the old balance. These
// read the same endpoints through the app's cache: one copy per workspace shared by every
// club page, a request cancelled when nobody needs it, a failure a page shows with a way
// to try again, and a refresh when a save changes that kind of record (invalidation.ts,
// api/dataChanged).

import { keepPreviousData, useQuery, type UseQueryResult } from '@tanstack/react-query';
import { getClubReport, getClubToday, type ClubReportRange } from '@/app/api/clubReports';
import { getMembers } from '@/app/api/members';
import { getCharges, getPayments, getMemberStatement } from '@/app/api/charges';
import { getGiftCards, getRedemptions } from '@/app/api/giftCards';
import { getTabs } from '@/app/api/tabs';
import { getSubscriptions } from '@/app/api/subscriptions';
import { getDonations } from '@/app/api/donations';
import { getLoyaltyLedger } from '@/app/api/loyalty';
import { getVisits } from '@/app/api/visits';
import {
  getCampaignAudience, getCampaignRecipients, getCampaigns, getSavedCampaignAudience, type Campaign, type CampaignPurpose, type SegmentFilter,
} from '@/app/api/campaigns';
import { getEventInvitations, getExpectedAttendance } from '@/app/api/eventInvitations';
import { getCommunications } from '@/app/api/communications';
import { getMemberConsent } from '@/app/api/consent';
import { getCatalog, type CatalogKind } from '@/app/api/catalog';
import { getHospitalitySettings } from '@/app/api/hospitalitySettings';
import { getBillingPreview, getBillingRuns } from '@/app/api/billing';
import { getEvent, getEvents } from '@/app/api/events';
import { getEventAttendees, getMemberRegistrations } from '@/app/api/eventAttendees';
import { getReservations, getResources } from '@/app/api/reservations';
import {
  getApplicationForm, getApplications, getContactMembership, getDealMembership, getLeadMembership, getMemberLinks,
} from '@/app/api/applications';
import { getHouseholds, getMemberHousehold } from '@/app/api/households';
import { getCircle, getCircles, INTERESTS_FIELD } from '@/app/api/circles';
import { queryKeys, workspacePrefix, type WorkspaceScope } from './queryKeys';
import { timed } from './queryClient';
import { useWorkspaceScope } from './useWorkspaceScope';

export function useClubMembers() {
  const ws = useWorkspaceScope();
  return useQuery({ queryKey: queryKeys.club.members(ws), queryFn: ({ signal }) => timed(signal, (s) => getMembers({ signal: s })) });
}

export function useClubCharges() {
  const ws = useWorkspaceScope();
  return useQuery({ queryKey: queryKeys.club.charges(ws), queryFn: ({ signal }) => timed(signal, (s) => getCharges({ signal: s })) });
}

export function useClubPayments() {
  const ws = useWorkspaceScope();
  return useQuery({ queryKey: queryKeys.club.payments(ws), queryFn: ({ signal }) => timed(signal, (s) => getPayments({ signal: s })) });
}

export function useGiftCards() {
  const ws = useWorkspaceScope();
  return useQuery({ queryKey: queryKeys.club.giftCards(ws), queryFn: ({ signal }) => timed(signal, (s) => getGiftCards({ signal: s })) });
}

export function useGiftCardRedemptions() {
  const ws = useWorkspaceScope();
  return useQuery({ queryKey: queryKeys.club.redemptions(ws), queryFn: ({ signal }) => timed(signal, (s) => getRedemptions({ signal: s })) });
}

export function useClubTabs() {
  const ws = useWorkspaceScope();
  return useQuery({ queryKey: queryKeys.club.tabs(ws), queryFn: ({ signal }) => timed(signal, (s) => getTabs({ signal: s })) });
}

export function useClubSubscriptions() {
  const ws = useWorkspaceScope();
  return useQuery({ queryKey: queryKeys.club.subscriptions(ws), queryFn: ({ signal }) => timed(signal, (s) => getSubscriptions({ signal: s })) });
}

export function useClubDonations() {
  const ws = useWorkspaceScope();
  return useQuery({ queryKey: queryKeys.club.donations(ws), queryFn: ({ signal }) => timed(signal, (s) => getDonations({ signal: s })) });
}

export function useLoyaltyLedger() {
  const ws = useWorkspaceScope();
  return useQuery({ queryKey: queryKeys.club.loyalty(ws), queryFn: ({ signal }) => timed(signal, (s) => getLoyaltyLedger({ signal: s })) });
}

export function useClubVisits() {
  const ws = useWorkspaceScope();
  return useQuery({ queryKey: queryKeys.club.visits(ws), queryFn: ({ signal }) => timed(signal, (s) => getVisits({ signal: s })) });
}

// Events and bookings, kept by the server (a seat or the waitlist, tickets on the ledger, the
// door; clashes and deposits). The pages read them here so a failed read shows as a failure
// with a retry, not as an empty list, and a save on one screen refreshes the others.

/** The club's events. Off with `enabled` false: a page both modules share, with the club turned off. */
export function useClubEvents(enabled = true) {
  const ws = useWorkspaceScope();
  return useQuery({ queryKey: queryKeys.club.events(ws), queryFn: ({ signal }) => timed(signal, (s) => getEvents({ signal: s })), enabled });
}

/** One event as the server keeps it now. Off while `id` is empty. */
export function useClubEvent(id: string) {
  const ws = useWorkspaceScope();
  return useQuery({
    queryKey: queryKeys.club.event(ws, id),
    queryFn: ({ signal }) => timed(signal, (s) => getEvent(id, { signal: s })),
    enabled: id.length > 0,
  });
}

/** Who is on an event's list, in the order they joined it. Off while `eventId` is empty. */
export function useEventAttendees(eventId: string) {
  const ws = useWorkspaceScope();
  return useQuery({
    queryKey: queryKeys.club.attendees(ws, eventId),
    queryFn: ({ signal }) => timed(signal, (s) => getEventAttendees(eventId, { signal: s })),
    enabled: eventId.length > 0,
  });
}

/** A member's registrations across events. Off while `memberId` is empty. */
export function useMemberRegistrations(memberId: string) {
  const ws = useWorkspaceScope();
  return useQuery({
    queryKey: queryKeys.club.memberRegistrations(ws, memberId),
    queryFn: ({ signal }) => timed(signal, (s) => getMemberRegistrations(memberId, { signal: s })),
    enabled: memberId.length > 0,
  });
}

export function useClubResources() {
  const ws = useWorkspaceScope();
  return useQuery({ queryKey: queryKeys.club.resources(ws), queryFn: ({ signal }) => timed(signal, (s) => getResources({ signal: s })) });
}

/** Bookings: the club's, or one member's (asked of the server by member id, not matched by email). */
export function useReservations(memberId: string | null = null, enabled = true) {
  const ws = useWorkspaceScope();
  return useQuery({
    queryKey: queryKeys.club.reservations(ws, memberId),
    queryFn: ({ signal }) => timed(signal, (s) => getReservations({ signal: s, memberId: memberId ?? undefined })),
    enabled,
  });
}

/**
 * Club Reports for a period, summed on the server. A new period keeps the last one's figures
 * on screen while it is read (marked as the earlier copy), rather than blanking the page.
 * No period (a custom one that ends before it starts) asks nothing and keeps the last figures.
 */
export function useClubReport(range: ClubReportRange | null) {
  const ws = useWorkspaceScope();
  return useQuery({
    queryKey: queryKeys.club.report(ws, range ?? {}),
    queryFn: ({ signal }) => timed(signal, (s) => getClubReport(range!, { signal: s })),
    enabled: !!range,
    placeholderData: keepPreviousData,
  });
}

/** What the club's day holds, counted on the server. */
export function useClubToday() {
  const ws = useWorkspaceScope();
  return useQuery({ queryKey: queryKeys.club.today(ws), queryFn: ({ signal }) => timed(signal, (s) => getClubToday({ signal: s })) });
}

/** A member's statement for [fromUtc, toUtc), from the server's ledger. Off until a member is picked. */
export function useMemberStatement(memberId: string | null, fromUtc: string, toUtc: string) {
  const ws = useWorkspaceScope();
  return useQuery({
    queryKey: queryKeys.club.statement(ws, memberId ?? '', fromUtc, toUtc),
    queryFn: ({ signal }) => timed(signal, (s) => getMemberStatement(memberId!, fromUtc, toUtc, { signal: s })),
    enabled: !!memberId,
  });
}

/** Membership applications, newest first. */
export function useApplications() {
  const ws = useWorkspaceScope();
  return useQuery({ queryKey: queryKeys.club.applications(ws), queryFn: ({ signal }) => timed(signal, (s) => getApplications({ signal: s })) });
}

/** The public application form's settings, or null before one is opened. Off for someone who may not see it. */
export function useApplicationForm(enabled = true) {
  const ws = useWorkspaceScope();
  return useQuery({
    queryKey: queryKeys.club.applicationForm(ws),
    queryFn: ({ signal }) => timed(signal, (s) => getApplicationForm({ signal: s })),
    enabled,
  });
}

/** Households, each with its people, primary first. */
export function useHouseholds() {
  const ws = useWorkspaceScope();
  return useQuery({ queryKey: queryKeys.club.households(ws), queryFn: ({ signal }) => timed(signal, (s) => getHouseholds({ signal: s })) });
}

/** The household a member is in (null when none). Off while `memberId` is empty. */
export function useMemberHousehold(memberId: string) {
  const ws = useWorkspaceScope();
  return useQuery({
    queryKey: queryKeys.club.memberHousehold(ws, memberId),
    queryFn: ({ signal }) => timed(signal, (s) => getMemberHousehold(memberId, { signal: s })),
    enabled: memberId.length > 0,
  });
}

/** A member's lead, contact and applications. Off while `memberId` is empty. */
export function useMemberLinks(memberId: string) {
  const ws = useWorkspaceScope();
  return useQuery({
    queryKey: queryKeys.club.memberLinks(ws, memberId),
    queryFn: ({ signal }) => timed(signal, (s) => getMemberLinks(memberId, { signal: s })),
    enabled: memberId.length > 0,
  });
}

/** The clubs within the club: one circle per option of the members' interests field. */
export function useCircles(field: string = INTERESTS_FIELD) {
  const ws = useWorkspaceScope();
  return useQuery({ queryKey: queryKeys.club.circles(ws, field), queryFn: ({ signal }) => timed(signal, (s) => getCircles(field, { signal: s })) });
}

/** One circle, its members and the events held for it. Off while `option` is empty. */
export function useCircle(option: string, field: string = INTERESTS_FIELD) {
  const ws = useWorkspaceScope();
  return useQuery({
    queryKey: queryKeys.club.circle(ws, field, option),
    queryFn: ({ signal }) => timed(signal, (s) => getCircle(option, field, { signal: s })),
    enabled: option.length > 0,
  });
}

/**
 * What a lead's, a contact's or a deal's page shows of the club: the member they are (for a
 * deal, the members it brought in), the applications, the household.
 */
export function usePersonMembership(kind: 'lead' | 'contact' | 'deal', id: string, enabled = true) {
  const ws = useWorkspaceScope();
  return useQuery({
    queryKey: queryKeys.club.personMembership(ws, kind, id),
    queryFn: ({ signal }) => timed(signal, (s) => (kind === 'lead'
      ? getLeadMembership(id, { signal: s })
      : kind === 'deal' ? getDealMembership(id, { signal: s }) : getContactMembership(id, { signal: s }))),
    enabled: enabled && id.length > 0,
  });
}

/** The price catalogue, of one kind or all, items taken off sale included. */
export function useClubCatalog(kind: CatalogKind | null = null) {
  const ws = useWorkspaceScope();
  return useQuery({
    queryKey: queryKeys.club.catalog(ws, kind),
    queryFn: ({ signal }) => timed(signal, (s) => getCatalog(kind ?? undefined, { signal: s })),
  });
}

/** The hospitality settings as the server applies them. */
export function useHospitalitySettings() {
  const ws = useWorkspaceScope();
  return useQuery({
    queryKey: queryKeys.club.settings(ws),
    queryFn: ({ signal }) => timed(signal, (s) => getHospitalitySettings({ signal: s })),
  });
}

/** The latest billing runs. Off for someone who may not see them. */
export function useBillingRuns(enabled = true) {
  const ws = useWorkspaceScope();
  return useQuery({
    queryKey: queryKeys.club.billingRuns(ws),
    queryFn: ({ signal }) => timed(signal, (s) => getBillingRuns({ signal: s })),
    enabled,
  });
}

/** What billing now would post. Off for someone who may not see it. */
export function useBillingPreview(enabled = true) {
  const ws = useWorkspaceScope();
  return useQuery({
    queryKey: queryKeys.club.billingPreview(ws),
    queryFn: ({ signal }) => timed(signal, (s) => getBillingPreview({ signal: s })),
    enabled,
  });
}

/** The list a page shows before its read arrives: one array, so what is worked out from it is not redone each render. */
export const NONE: never[] = [];

/** What a page that reads several lists shows: still loading, failed with nothing to show, or failed with a copy still on screen. */
export interface ClubReads {
  /** A first read is on its way. */
  loading: boolean;
  /** A read failed with nothing read before it: show the failure, not an empty list. */
  failed: boolean;
  /** A refresh failed while an earlier copy is on screen. */
  stale: boolean;
  error: unknown;
  /** A retry is on its way. */
  retrying: boolean;
  /** Read every list again; what a page awaits after a save of its own. */
  reload: () => Promise<void>;
}

/** The state of a page's reads, taken together. */
export function useClubReads(...queries: UseQueryResult<unknown>[]): ClubReads {
  const failedQuery = queries.find((q) => q.isError && q.data === undefined);
  const staleQuery = queries.find((q) => q.isError && q.data !== undefined);
  return {
    // A read with nothing yet that is on its way; a disabled one (no member picked) is not loading.
    loading: queries.some((q) => q.isPending && q.fetchStatus !== 'idle'),
    failed: failedQuery !== undefined,
    stale: failedQuery === undefined && staleQuery !== undefined,
    error: (failedQuery ?? staleQuery)?.error,
    retrying: queries.some((q) => q.isFetching),
    // A read that is off (a statement before a member is picked) stays off: refetch would run it anyway.
    reload: async () => {
      await Promise.all(queries.filter((q) => q.isEnabled).map((q) => q.refetch()));
    },
  };
}

// The communications pages: campaigns and their recipients, the communications log, and a
// member's consent. The fourth part of each key is the kind of record api/dataChanged
// names, so a save refreshes exactly these: sending a campaign writes member messages
// (communications), and a consent answer is saved under its member (members).

const key = (s: WorkspaceScope, resource: string, ...rest: unknown[]) => [...workspacePrefix(s), resource, ...rest] as const;

export const clubKeys = {
  campaigns: (s: WorkspaceScope) => key(s, 'campaigns', 'all'),
  recipients: (s: WorkspaceScope, campaignId: string) => key(s, 'campaigns', 'recipients', campaignId),
  // Read again when members change (a tier, a status) as well as campaigns: who a segment reaches is theirs.
  audience: (s: WorkspaceScope, params: object) => key(s, 'campaigns', 'audience', params),
  savedAudience: (s: WorkspaceScope, campaignId: string) => key(s, 'campaigns', 'audience', 'saved', campaignId),
  // An event's invitations and its expected attendance: read again when its list changes (an
  // answer registers, a check-in shows who came), so they sit under 'events'.
  invitations: (s: WorkspaceScope, eventId: string) => key(s, 'events', 'invitations', eventId),
  expectedAttendance: (s: WorkspaceScope, eventId: string) => key(s, 'events', 'expected', eventId),
  communications: (s: WorkspaceScope, memberId: string | null) => key(s, 'communications', memberId ?? 'all'),
  memberConsent: (s: WorkspaceScope, memberId: string) => key(s, 'members', 'consent', memberId),
  // The same list as queryKeys.club.members, which useClubMembers reads.
  members: queryKeys.club.members,
} as const;

export function useCampaigns() {
  const ws = useWorkspaceScope();
  return useQuery({
    queryKey: clubKeys.campaigns(ws),
    queryFn: ({ signal }) => timed(signal, (s) => getCampaigns({ signal: s })),
    // Send answers at once and the server works through the members in the background:
    // while a campaign is sending, its figures are read again every few seconds until it is done.
    refetchInterval: (query) => (query.state.data?.some((c) => c.status === 'Sending') ? 4000 : false),
  });
}

/** One campaign's members and where each message stands. Off while `campaignId` is null. */
export function useCampaignRecipients(campaignId: string | null) {
  const ws = useWorkspaceScope();
  return useQuery({
    queryKey: clubKeys.recipients(ws, campaignId ?? ''),
    queryFn: ({ signal }) => timed(signal, (s) => getCampaignRecipients(campaignId!, { signal: s })),
    enabled: campaignId != null,
  });
}

/** Who a campaign for this segment and purpose would reach now. Off while `enabled` is false. */
export function useCampaignAudience(segment: SegmentFilter, purpose: CampaignPurpose, enabled = true) {
  const ws = useWorkspaceScope();
  return useQuery({
    queryKey: clubKeys.audience(ws, { segment, purpose }),
    queryFn: ({ signal }) => timed(signal, (s) => getCampaignAudience(segment, purpose, { signal: s })),
    enabled,
  });
}

/** Who a saved campaign would reach now, counted as its send will count it. Off while `campaign` is null. */
export function useSavedCampaignAudience(campaign: Campaign | null) {
  const ws = useWorkspaceScope();
  return useQuery({
    queryKey: clubKeys.savedAudience(ws, campaign?.id ?? ''),
    queryFn: ({ signal }) => timed(signal, (s) => getSavedCampaignAudience(campaign!, { signal: s })),
    enabled: campaign != null,
  });
}

/** Everyone invited to an event, with where each stands. Off while `eventId` is empty or `enabled` is false. */
export function useEventInvitations(eventId: string, enabled = true) {
  const ws = useWorkspaceScope();
  return useQuery({
    queryKey: clubKeys.invitations(ws, eventId),
    queryFn: ({ signal }) => timed(signal, (s) => getEventInvitations(eventId, { signal: s })),
    enabled: enabled && eventId.length > 0,
  });
}

/** How many of those with a seat at an event are likely to come: an estimate. */
export function useExpectedAttendance(eventId: string, enabled = true) {
  const ws = useWorkspaceScope();
  return useQuery({
    queryKey: clubKeys.expectedAttendance(ws, eventId),
    queryFn: ({ signal }) => timed(signal, (s) => getExpectedAttendance(eventId, { signal: s })),
    enabled: enabled && eventId.length > 0,
  });
}

/** The communications log, the club's or one member's. */
export function useCommunications(memberId: string | null = null) {
  const ws = useWorkspaceScope();
  return useQuery({
    queryKey: clubKeys.communications(ws, memberId),
    queryFn: ({ signal }) => timed(signal, (s) => getCommunications(memberId ? { memberId } : {}, { signal: s })),
  });
}

export function useMemberConsent(memberId: string) {
  const ws = useWorkspaceScope();
  return useQuery({
    queryKey: clubKeys.memberConsent(ws, memberId),
    queryFn: ({ signal }) => timed(signal, (s) => getMemberConsent(memberId, { signal: s })),
    enabled: memberId.length > 0,
  });
}
