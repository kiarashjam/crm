// Welcome & portal: when a lead becomes a deal, the person is handed to the
// workspace's own portal (Pavillon 46's member area, say). The portal opens their
// account and sends the welcome email with a link to set a password, and reports
// each step back. CadenceE never sends the welcome email itself.
//
// Server only: in demo mode there is no portal to hand anyone to, so the settings
// read as "not set up" and nothing is sent.

import { authFetchJson, servesDemoData } from './apiClient';

export type OnboardingLanguage = 'fr' | 'en';

/** The welcome email in one language. Neither a subject nor HTML: the language has none, and is never sent another language's (see welcomeEmailMissing). */
export interface OnboardingEmail {
  language: OnboardingLanguage;
  subject?: string | null;
  html?: string | null;
}

export interface OnboardingSettings {
  webhookUrl?: string | null;
  hasSecret: boolean;
  secretHint?: string | null;
  enabled: boolean;
  /** The default language's welcome email (see `emails` for every language). */
  emailSubject?: string | null;
  emailHtml?: string | null;
  /** The welcome email in each language it is written in. Absent from a server that predates languages. */
  emails?: OnboardingEmail[];
  /** The language a handoff starts in, when none is chosen for the person. */
  defaultLanguage: OnboardingLanguage;
  addToClubMembers: boolean;
  /** An address and a secret: handoffs can go. */
  configured: boolean;
  updatedAtUtc?: string | null;
  /** Placeholders CadenceE fills. */
  cadenceFields: string[];
  /** Placeholders the portal fills: the set-password link, the portal's address, the login. */
  receiverFields: string[];
  /** Who the welcome is from. Empty: the organization's name (defaultSenderName). */
  senderName?: string | null;
  /** The address it is from. Empty: the portal's own; used only on a domain the portal may send for. */
  senderEmail?: string | null;
  /** Where replies go. Empty: the organization's sending address (defaultReplyTo). */
  replyTo?: string | null;
  defaultSenderName?: string | null;
  defaultReplyTo?: string | null;
  /** The website's page where a lead books a meeting, with their invitation from a lead newsletter. */
  bookingPageUrl?: string | null;
}

export interface SaveOnboardingSettings {
  webhookUrl?: string | null;
  enabled?: boolean;
  /** The welcome email in every language; one left out, or blank, has none of its own. */
  emails?: OnboardingEmail[];
  /** The default language's, for a server that predates languages (one that knows them reads `emails`). */
  emailSubject?: string | null;
  emailHtml?: string | null;
  defaultLanguage?: OnboardingLanguage;
  addToClubMembers?: boolean;
  senderName?: string | null;
  senderEmail?: string | null;
  replyTo?: string | null;
  /** The meeting booking page (https). Left out: kept as it is; empty: taken away. */
  bookingPageUrl?: string | null;
}

export interface OnboardingPreviewRequest {
  dealId?: string;
  name?: string;
  email?: string;
  company?: string;
  dealName?: string;
  welcomeMessage?: string;
  startsOnUtc?: string | null;
  startUndetermined?: boolean;
  language?: OnboardingLanguage;
  /** Left out or empty: the workspace's saved one in that language, unless `emailAsGiven`. */
  emailSubject?: string | null;
  emailHtml?: string | null;
  /**
   * The subject and HTML are the email as it stands, not yet saved (the settings page): one left
   * empty is empty (the default subject, the portal's design), never the saved one in its place.
   */
  emailAsGiven?: boolean;
}

export interface OnboardingPreview {
  subject: string;
  html: string;
  /** No HTML of the workspace's own: the portal sends its own design, and this is a stand-in. */
  usesReceiverDesign: boolean;
  /** Placeholders nobody fills, as written. */
  unknown: string[];
  fromName?: string | null;
  /** The address asked for; none means the portal's own. */
  fromEmail?: string | null;
  replyTo?: string | null;
}

export interface StartOnboardingRequest {
  leadId?: string;
  welcomeMessage?: string;
  /** yyyy-mm-dd; left out, the start is still to be decided. */
  startsOnUtc?: string | null;
  startUndetermined?: boolean;
  language?: OnboardingLanguage;
  emailSubject?: string | null;
  emailHtml?: string | null;
  addToClubMembers?: boolean;
}

export type OnboardingStatus = 'queued' | 'delivered' | 'account_ready' | 'welcomed' | 'active' | 'failed';

export interface OnboardingStep {
  key: string;
  atUtc: string;
  detail?: string | null;
}

export interface OnboardingDelivery {
  status: string;
  attempts: number;
  lastStatusCode?: number | null;
  lastError?: string | null;
  sentAtUtc?: string | null;
  nextAttemptAtUtc?: string | null;
}

export interface Onboarding {
  id: string;
  dealId: string;
  leadId?: string | null;
  contactId?: string | null;
  clubMemberId?: string | null;
  name: string;
  email: string;
  language: OnboardingLanguage;
  welcomeMessage?: string | null;
  startsOnUtc?: string | null;
  startUndetermined: boolean;
  status: OnboardingStatus;
  steps: OnboardingStep[];
  delivery?: OnboardingDelivery | null;
  externalAccountId?: string | null;
  canResend: boolean;
  createdAtUtc: string;
  updatedAtUtc: string;
}

const NOT_SET_UP: OnboardingSettings = {
  webhookUrl: null,
  hasSecret: false,
  enabled: false,
  defaultLanguage: 'fr',
  addToClubMembers: true,
  configured: false,
  cadenceFields: ['firstName', 'lastName', 'name', 'email', 'company', 'dealName', 'welcomeMessage', 'startDate', 'senderName', 'workspace'],
  receiverFields: ['setPasswordUrl', 'portalUrl', 'loginEmail', 'referralCode'],
};

const DEMO_MESSAGE = 'Welcome & portal hands people to your own portal, so it works with the server, not in demo mode.';

export async function getOnboardingSettings(): Promise<OnboardingSettings> {
  if (servesDemoData()) return NOT_SET_UP;
  return authFetchJson<OnboardingSettings>('/api/onboarding/settings');
}

export async function saveOnboardingSettings(request: SaveOnboardingSettings): Promise<OnboardingSettings> {
  if (servesDemoData()) throw new Error(DEMO_MESSAGE);
  return authFetchJson<OnboardingSettings>('/api/onboarding/settings', { method: 'PUT', body: JSON.stringify(request) });
}

/** A new signing secret, shown this once. */
export async function newOnboardingSecret(): Promise<string> {
  if (servesDemoData()) throw new Error(DEMO_MESSAGE);
  return (await authFetchJson<{ secret: string }>('/api/onboarding/settings/secret', { method: 'POST' })).secret;
}

export async function testOnboardingPortal(): Promise<{
  ok: boolean; statusCode?: number | null; error?: string | null; fromName?: string | null; fromEmail?: string | null;
  /** Why the portal could not report a handoff's progress back to this CRM, or null. */
  callbackProblem?: string | null;
}> {
  if (servesDemoData()) throw new Error(DEMO_MESSAGE);
  return authFetchJson('/api/onboarding/settings/test', { method: 'POST' });
}

export async function previewOnboarding(request: OnboardingPreviewRequest): Promise<OnboardingPreview> {
  if (servesDemoData()) throw new Error(DEMO_MESSAGE);
  return authFetchJson<OnboardingPreview>('/api/onboarding/preview', { method: 'POST', body: JSON.stringify(request) });
}

/**
 * The welcome email as the preview shows it, for its sample member, sent by this CRM's mail
 * to `to` (or, left out, to whoever asks), marked as a test, to see it in a mail app.
 */
export async function sendOnboardingTestEmail(request: OnboardingPreviewRequest & { to?: string }): Promise<{ to: string; status: 'sent' | 'queued' }> {
  if (servesDemoData()) throw new Error(DEMO_MESSAGE);
  return authFetchJson('/api/onboarding/test-email', { method: 'POST', body: JSON.stringify(request) });
}

export async function startOnboarding(dealId: string, request: StartOnboardingRequest): Promise<Onboarding> {
  if (servesDemoData()) throw new Error(DEMO_MESSAGE);
  return authFetchJson<Onboarding>(`/api/deals/${dealId}/onboarding`, { method: 'POST', body: JSON.stringify(request) });
}

/**
 * The language a welcome for the deal's person starts in: the one set on their lead, else the
 * workspace's. Null when it could not be read: the welcome then starts in the workspace's.
 */
export async function getDealWelcomeLanguage(dealId: string): Promise<OnboardingLanguage | null> {
  if (servesDemoData()) return null;
  const answer = await authFetchJson<{ language: string; fromLead: boolean }>(`/api/deals/${dealId}/onboarding/language`);
  return answer?.language === 'fr' || answer?.language === 'en' ? answer.language : null;
}

export async function getDealOnboarding(dealId: string): Promise<Onboarding[]> {
  if (servesDemoData()) return [];
  return (await authFetchJson<Onboarding[]>(`/api/deals/${dealId}/onboarding`)) ?? [];
}

export async function resendOnboarding(id: string): Promise<Onboarding> {
  if (servesDemoData()) throw new Error(DEMO_MESSAGE);
  return authFetchJson<Onboarding>(`/api/onboarding/${id}/resend`, { method: 'POST' });
}

/** The languages a welcome email can be written in, in the order the settings offer them. */
export const ONBOARDING_LANGUAGES: readonly OnboardingLanguage[] = ['fr', 'en'];

/** Whether something is written for a welcome email: a subject or HTML. */
export function emailWritten(email?: { subject?: string | null; html?: string | null } | null): boolean {
  return Boolean(email?.subject?.trim() || email?.html?.trim());
}

/**
 * The workspace's welcome email in each language it is written in: `emails`, or, from a server
 * that predates languages, its one email as the default language's.
 */
export function welcomeEmails(settings: OnboardingSettings | null | undefined): OnboardingEmail[] {
  if (!settings) return [];
  const emails = settings.emails
    ?? [{ language: settings.defaultLanguage, subject: settings.emailSubject, html: settings.emailHtml }];
  return emails.filter((e) => emailWritten(e));
}

/**
 * The welcome email a handoff in `language` gets, as the server picks it: the one written in
 * that language. Null when there is none in it: with none in any language the portal sends its
 * own design; with one in another language only, the handoff is refused (see
 * welcomeEmailMissing), never sent the other language's letter.
 */
export function welcomeEmailFor(emails: OnboardingEmail[], language: OnboardingLanguage): OnboardingEmail | null {
  return emails.find((e) => e.language === language && emailWritten(e)) ?? null;
}

/**
 * When a welcome in `language` cannot go: the workspace wrote its welcome email in another
 * language but not in this one. Names a language it can go in instead (the default, if written).
 */
export function welcomeEmailMissing(
  emails: OnboardingEmail[], language: OnboardingLanguage, defaultLanguage: OnboardingLanguage,
): { missing: OnboardingLanguage; instead: OnboardingLanguage } | null {
  const written = emails.filter((e) => emailWritten(e));
  if (written.length === 0 || written.some((e) => e.language === language)) return null;
  const instead = written.find((e) => e.language === defaultLanguage) ?? written[0]!;
  return { missing: language, instead: instead.language };
}

/** "Pavillon 46 <hello@pavillon46.ch>", or the name alone when the portal uses its own address. */
export function senderLabel(name?: string | null, email?: string | null): string {
  if (name && email) return `${name} <${email}>`;
  return name || email || '';
}

/** Whether the portal has nothing more to report for now: they are in, or it stopped. */
export function onboardingSettled(o: Onboarding): boolean {
  return o.status === 'active' || o.status === 'failed' || (o.status === 'welcomed' && Date.now() - Date.parse(o.updatedAtUtc) > 60_000);
}
