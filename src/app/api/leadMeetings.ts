// The meetings a lead asked for on the workspace's website, on the lead's page: each is a
// request until someone here approves or declines it.
//
// The answer is the website's to carry out: it holds the time and writes to the person (the
// confirmation, or that the time cannot be taken). So approving or declining asks the server,
// which asks the website first and changes nothing here until the website has taken it.
//
// No demo-mode fallback for the two answers: a request that pretends to be approved, with
// nobody written to, is worse than one that says it needs a server. The list is simply empty
// there.
//
// Mirrors backend/src/ACI.Application/DTOs/LeadNewsletterDtos.cs (JSON in camelCase).

import { authFetchJson, servesDemoData, type RequestOptions } from './apiClient';

/** "requested" waits for an answer; "booked" is confirmed. The server may add others: show any other as it is. */
export type LeadMeetingStatus = 'requested' | 'booked' | 'declined' | 'cancelled' | (string & {});

/** How the person asked to meet. */
export type LeadMeetingType = 'video' | 'address' | 'hotel' | 'in_person' | 'phone' | (string & {});

export interface LeadMeeting {
  id: string;
  leadId: string;
  /** The booking code of the invitation it came from (RDV-XXXX); null for someone who was not invited. */
  code: string | null;
  startsAtUtc: string;
  /** The offset, in minutes, the website gave the time in: the time as the person read it. */
  offsetMinutes: number;
  durationMinutes: number | null;
  meetingType: LeadMeetingType | null;
  /** The address or the hotel the person named. */
  place: string | null;
  status: LeadMeetingStatus;
  createdAtUtc: string;
  /** When it was approved, declined or cancelled. */
  decidedAtUtc: string | null;
}

export interface LeadMeetingDecision {
  meeting: LeadMeeting;
  /** Whether the website wrote to the person. False: tell them yourself. */
  emailed: boolean;
}

/**
 * Why an answer was refused (`ApiError.code`). "Meeting.AlreadyProcessed": answered meanwhile,
 * here or on the website. "Meeting.Past": its time has gone by, so it can only be declined.
 * The others mean the website did not take it, and nothing changed.
 */
export type LeadMeetingRefusal =
  | 'Meeting.NotFound' | 'Meeting.AlreadyProcessed' | 'Meeting.Past' | 'Meeting.NotSetUp'
  | 'Meeting.SendFailed' | 'Meeting.SiteUnknown' | 'Meeting.SiteOutdated';

/** Thrown in demo mode, where there is no website to tell and nobody to write to. */
export class MeetingsNeedServerError extends Error {
  constructor() {
    super('Answering a meeting request needs a connected server. In demo mode there is no website to tell.');
    this.name = 'MeetingsNeedServerError';
  }
}

/** The lead's meetings, the one asked for last first. None in demo mode. */
export async function getLeadMeetings(leadId: string, options: RequestOptions = {}): Promise<LeadMeeting[]> {
  if (servesDemoData()) return [];
  return authFetchJson<LeadMeeting[]>(`/api/leads/${encodeURIComponent(leadId)}/meetings`, { signal: options.signal });
}

async function decide(meetingId: string, decision: 'approve' | 'decline'): Promise<LeadMeetingDecision> {
  if (servesDemoData()) throw new MeetingsNeedServerError();
  return authFetchJson<LeadMeetingDecision>(`/api/leads/meetings/${encodeURIComponent(meetingId)}/${decision}`, { method: 'POST' });
}

/** Confirms the meeting: the website emails the person that it is confirmed, with the time and the place. */
export function approveLeadMeeting(meetingId: string): Promise<LeadMeetingDecision> {
  return decide(meetingId, 'approve');
}

/** Declines the request: the website frees the time and asks the person to choose another. */
export function declineLeadMeeting(meetingId: string): Promise<LeadMeetingDecision> {
  return decide(meetingId, 'decline');
}
