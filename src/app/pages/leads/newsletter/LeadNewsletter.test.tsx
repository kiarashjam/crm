// Leads › Invite to a meeting: a newsletter inviting the leads chosen to book a meeting, each
// with a link and a code of their own. The server counts who it goes to, renders the email
// and sends it; the dialog chooses, shows and confirms. Only someone who may send it sees it.
// The letter is the club's Invitation, or the one the workspace saved of it.

import { beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { http, HttpResponse } from 'msw';
import { server } from '@/test/mocks/server';
import type { Organization } from '@/app/api/organizations';
import type {
  NewsletterAudience, NewsletterAudienceRequest, NewsletterPreview, NewsletterSendRequest, NewsletterSetup,
} from '@/app/api/leadNewsletter';

const state = vi.hoisted(() => ({ org: null as Organization | null, readOnly: false }));
vi.mock('@/app/contexts/OrgContext', () => ({
  useOrgOptional: () => ({ currentOrg: state.org, currentOrgId: state.org?.id ?? null, isReadOnly: state.readOnly }),
}));

const { LeadNewsletterButton } = await import('./LeadNewsletterButton');
const { defaultWords, serialiseSavedLetter } = await import('./letter');

const BASE = 'http://api.test';
const API = `${BASE}/api/leads/newsletter`;
const STATUSES = ['New', 'Contacted', 'Connected', 'Lost / Not Interested'];
const LEA = '11111111-1111-4111-8111-111111111111';
const MARC = '22222222-2222-4222-8222-222222222222';

const owner = (over: Partial<Organization> = {}): Organization => ({
  id: 'org-1', name: 'Pavillon 46', ownerUserId: 'u-owner', isOwner: true, role: 0, ...over,
});

function setup(over: Partial<NewsletterSetup> = {}): NewsletterSetup {
  return {
    bookingLinkAvailable: true, bookingProblem: null, bookingPageUrl: 'https://pavillon46.ch/rendez-vous',
    fields: ['firstName', 'lastName', 'name', 'bookingUrl', 'bookingCode', 'workspace'],
    workspace: 'Pavillon 46', defaultLanguage: 'fr', fromName: 'Pavillon 46', replyTo: 'hello@pavillon46.ch', maxRecipients: 2000,
    ...over,
  };
}

function audience(over: Partial<NewsletterAudience> = {}): NewsletterAudience {
  return {
    matching: 27, willReceive: 23, noEmail: 2, doNotContact: 1, suppressed: 1, duplicates: 0,
    recipients: [
      { leadId: LEA, name: 'Léa Martin', email: 'lea@example.ch', status: 'New' },
      { leadId: MARC, name: 'Marc Favre', email: 'marc@example.ch', status: 'Contacted' },
    ],
    leftOut: [
      { leadId: 'e', name: 'Eva Roth', email: null, status: 'New', reason: 'no_email' },
      { leadId: 'b', name: 'Bruno Keller', email: 'bruno@example.ch', status: 'Contacted', reason: 'do_not_contact' },
      { leadId: 'n', name: 'Noémie Blanc', email: 'noemie@example.ch', status: 'New', reason: 'suppressed' },
    ],
    maxRecipients: 2000,
    ...over,
  };
}

function preview(over: Partial<NewsletterPreview> = {}): NewsletterPreview {
  return {
    subject: 'Léa, prenons rendez-vous', html: '<!DOCTYPE html><html><body><p>Bonjour Léa,</p><a href="https://pavillon46.ch/rendez-vous?invite=x.y">Réserver</a></body></html>',
    text: 'Bonjour Léa,', sampleName: 'Léa Martin', sampleEmail: 'lea@example.ch', bookingCode: 'RDV-7K2Q', unknown: [],
    bookingProblem: null, fromName: 'Pavillon 46', replyTo: 'hello@pavillon46.ch',
    ...over,
  };
}

/** What the dialog asked the server, in order. */
const asked = vi.hoisted(() => ({
  audience: [] as NewsletterAudienceRequest[],
  preview: [] as Record<string, unknown>[],
  test: [] as Record<string, unknown>[],
  send: [] as NewsletterSendRequest[],
  /** Each letter saved, as the server was given it. */
  letter: [] as { letter: string | null }[],
}));

/** The images of an invitation a workspace saved: its logo, a cover and a QR code, no photos and no monogram. */
const SAVED_IMAGES = {
  logo: 'https://img.example/saved-logo.png', cover: 'https://img.example/saved-cover.jpg', photos: [], monogram: null,
  qr: 'https://img.example/saved-qr.png',
};

/** An invitation a workspace saved: its own words in each language, and its images. */
const SAVED = serialiseSavedLetter({
  images: SAVED_IMAGES,
  fr: { ...defaultWords('fr'), subject: 'Votre invitation au {{workspace}}', title: 'Bienvenue au {{workspace}}', button: 'Réserver une visite' },
  en: { ...defaultWords('en'), subject: 'Your invitation to {{workspace}}', button: 'Reserve a visit' },
});

/**
 * The server: the count follows the statuses chosen, everything else answers as given.
 * `letter` is the invitation it keeps for the workspace: none unless given, and "missing"
 * for a server that does not keep one yet.
 */
function serve({ setupOver = {}, send, letter = null }: {
  setupOver?: Partial<NewsletterSetup>;
  send?: () => Response;
  letter?: string | null | 'missing';
} = {}) {
  let kept = letter === 'missing' ? null : letter;
  server.use(
    http.get(`${API}/letter`, () => (letter === 'missing'
      ? new HttpResponse(null, { status: 404 })
      : HttpResponse.json({ letter: kept, updatedAtUtc: kept ? '2026-12-01T09:00:00Z' : null }))),
    http.put(`${API}/letter`, async ({ request }) => {
      if (letter === 'missing') return new HttpResponse(null, { status: 404 });
      const body = (await request.json()) as { letter: string | null };
      asked.letter.push(body);
      kept = body.letter;
      return HttpResponse.json({ letter: kept, updatedAtUtc: '2026-12-16T10:00:00Z' });
    }),
    // The welcome letter, whose photos and logo dress an invitation nobody has saved yet.
    http.get(`${BASE}/api/onboarding/settings`, () => HttpResponse.json({
      hasSecret: true, enabled: true, defaultLanguage: 'fr', addToClubMembers: true, configured: true, cadenceFields: [], receiverFields: [],
      emailHtml: '<img src="https://img.example/hero.jpg" width="600"><p>Bonjour</p><img src="https://img.example/pool.jpg">'
        + '<img src="https://img.example/salon.jpg"><img src="https://img.example/logo.png" height="42">',
    })),
    http.get(`${API}/setup`, () => HttpResponse.json(setup(setupOver))),
    http.post(`${API}/audience`, async ({ request }) => {
      const body = (await request.json()) as NewsletterAudienceRequest;
      asked.audience.push(body);
      const without = (s: string) => body.excludeStatuses?.includes(s);
      return HttpResponse.json(without('Contacted') ? audience({ matching: 14, willReceive: 12, recipients: audience().recipients.slice(0, 1) }) : audience());
    }),
    http.post(`${API}/preview`, async ({ request }) => {
      asked.preview.push((await request.json()) as Record<string, unknown>);
      return HttpResponse.json(preview());
    }),
    http.post(`${API}/test`, async ({ request }) => {
      const body = (await request.json()) as Record<string, unknown>;
      asked.test.push(body);
      return HttpResponse.json({ to: (body.to as string | null) ?? 'owner@pavillon46.ch', status: 'sent' });
    }),
    http.post(`${API}/send`, async ({ request }) => {
      asked.send.push((await request.json()) as NewsletterSendRequest);
      return send?.() ?? HttpResponse.json({
        id: asked.send[0]?.sendId, status: 'sent', recipients: 23, leftOut: 4, alreadySent: false, createdAtUtc: '2026-11-17T10:00:00Z',
      });
    }),
  );
}

beforeEach(() => {
  localStorage.clear();
  vi.stubEnv('VITE_API_URL', BASE);
  localStorage.setItem('aci_token', 'session');
  localStorage.setItem('aci_user', JSON.stringify({ id: 'u-owner', name: 'Anna Keller', email: 'owner@pavillon46.ch' }));
  state.org = owner();
  state.readOnly = false;
  asked.audience = [];
  asked.preview = [];
  asked.test = [];
  asked.send = [];
  asked.letter = [];
});

function renderButton() {
  return render(
    <MemoryRouter>
      <LeadNewsletterButton
        statuses={STATUSES}
        sources={['Website', 'Referral']}
        members={[{ userId: 'u-owner', name: 'Anna Keller', email: 'owner@pavillon46.ch' }, { userId: 'u-ben', name: 'Ben Roth' }]}
      />
    </MemoryRouter>,
  );
}

const last = <T,>(list: T[]): T | undefined => list[list.length - 1];

const count = () => screen.getByText(/will receive it/).closest('[role="status"]');

async function open(user: ReturnType<typeof userEvent.setup>) {
  renderButton();
  await user.click(screen.getByRole('button', { name: 'Invite to a meeting' }));
  const dialog = await screen.findByRole('dialog', { name: 'Invite to a meeting' });
  await waitFor(() => expect(count()).toHaveTextContent('23 leads will receive it'), { timeout: 3000 });
  return dialog;
}

async function toEmail(user: ReturnType<typeof userEvent.setup>) {
  await user.click(screen.getByRole('button', { name: /Next: the email/ }));
  return screen.findByTitle('Email preview', undefined, { timeout: 3000 });
}

describe('inviting leads to a meeting', () => {
  it("goes only to people who read the letter's language, says how many read another, and counts again for the other", async () => {
    serve();
    server.use(http.post(`${API}/audience`, async ({ request }) => {
      const body = (await request.json()) as NewsletterAudienceRequest;
      asked.audience.push(body);
      if (!body.language) return HttpResponse.json(audience({ matching: 27, willReceive: 27, noEmail: 0, doNotContact: 0, suppressed: 0, leftOut: [] }));
      const french = body.language === 'fr';
      return HttpResponse.json(audience({
        willReceive: french ? 21 : 3, noEmail: 0, doNotContact: 0, suppressed: 0, otherLanguage: french ? 6 : 24,
        leftOut: [{ leadId: 'x', name: 'Emma Stone', email: 'emma@example.com', status: 'New', reason: 'other_language' }],
      }));
    }));
    const user = userEvent.setup();
    renderButton();
    await user.click(screen.getByRole('button', { name: 'Invite to a meeting' }));
    const dialog = await screen.findByRole('dialog', { name: 'Invite to a meeting' });
    await waitFor(() => expect(count()).toHaveTextContent('21 leads will receive it'), { timeout: 3000 });

    // Not a choice: someone who chose English never gets the French letter.
    expect(within(dialog).getByText('Goes only to people who read French')).toBeInTheDocument();
    expect(within(dialog).queryByRole('switch', { name: /people who read/ })).not.toBeInTheDocument();
    expect(last(asked.audience)).toMatchObject({ language: 'fr' });
    expect(within(dialog).getByText('6 leads read another language')).toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: /6 left out/ }));
    expect(within(dialog).getByRole('list', { name: 'Why they are left out' })).toHaveTextContent('Reads another language');

    // The English letter, for the English readers: the letter's language and the count follow.
    await user.click(within(within(dialog).getByRole('group', { name: 'Letter in' })).getByRole('button', { name: 'English' }));
    await waitFor(() => expect(count()).toHaveTextContent('3 leads will receive it'), { timeout: 3000 });
    expect(last(asked.audience)).toMatchObject({ language: 'en' });
    expect(within(dialog).getByText('Goes only to people who read English')).toBeInTheDocument();
    // Every count asked for the letter's language: never everyone, whatever they read.
    expect(asked.audience.every((body) => body.language === 'fr' || body.language === 'en')).toBe(true);
  });

  it('is offered only to someone who may send it', async () => {
    serve();
    state.org = owner({ isOwner: false, role: 1, permissions: ['records.export'] });
    const { unmount } = renderButton();
    expect(screen.queryByRole('button', { name: 'Invite to a meeting' })).not.toBeInTheDocument();
    unmount();

    // A viewer, whatever their role says.
    state.org = owner();
    state.readOnly = true;
    const again = renderButton();
    expect(screen.queryByRole('button', { name: 'Invite to a meeting' })).not.toBeInTheDocument();
    again.unmount();

    // Someone who may edit records, which sending takes.
    state.org = owner({ isOwner: false, role: 1, permissions: ['records.edit'] });
    state.readOnly = false;
    renderButton();
    expect(screen.getByRole('button', { name: 'Invite to a meeting' })).toBeInTheDocument();
  });

  it('is not offered in demo mode, where there is no server to send it', () => {
    vi.stubEnv('VITE_API_URL', '');
    renderButton();
    expect(screen.queryByRole('button', { name: 'Invite to a meeting' })).not.toBeInTheDocument();
  });

  it('leaves the lost and not interested out at first, and counts again as the statuses change', async () => {
    serve();
    const user = userEvent.setup();
    const dialog = await open(user);

    // Asked for once the filters rested: not the lost, only the statuses on, only French readers.
    expect(asked.audience[0]).toEqual({
      includeStatuses: ['New', 'Contacted', 'Connected'],
      excludeStatuses: ['Lost / Not Interested'],
      language: 'fr',
    });
    const statuses = within(dialog).getByRole('group', { name: 'Status' });
    expect(within(statuses).getByRole('button', { name: /Lost \/ Not Interested/ })).toHaveAttribute('aria-pressed', 'false');
    expect(within(statuses).getByRole('button', { name: /^New/ })).toHaveAttribute('aria-pressed', 'true');

    await user.click(within(statuses).getByRole('button', { name: /^Contacted/ }));
    await waitFor(() => expect(count()).toHaveTextContent('12 leads will receive it'), { timeout: 3000 });
    expect(last(asked.audience)).toMatchObject({
      includeStatuses: ['New', 'Connected'],
      excludeStatuses: ['Contacted', 'Lost / Not Interested'],
    });

    // More filters: a source, the leads of nobody, the converted too.
    await user.click(within(dialog).getByRole('button', { name: /More filters/ }));
    await user.click(within(dialog).getByRole('button', { name: /^Referral/ }));
    await user.click(within(dialog).getByRole('button', { name: /^Unassigned/ }));
    await user.click(within(dialog).getByRole('switch', { name: 'Converted leads too' }));
    await waitFor(() => expect(last(asked.audience)).toMatchObject({ sources: ['Referral'], unassigned: true, includeConverted: true }), { timeout: 3000 });

    // None at all: nothing to count, nowhere to go.
    for (const name of [/^New/, /^Connected/]) await user.click(within(statuses).getByRole('button', { name }));
    const panel = within(dialog).getByRole('complementary', { name: 'Who receives it' });
    expect(await within(panel).findByText('Pick at least one status.')).toBeInTheDocument();
    expect(count()).toHaveTextContent('0 will receive it');
    expect(within(dialog).getByRole('button', { name: /Next: the email/ })).toBeDisabled();
  });

  it('shows who is left out, and why', async () => {
    serve();
    const user = userEvent.setup();
    const dialog = await open(user);

    expect(within(dialog).getByText('Léa Martin')).toBeInTheDocument();
    expect(within(dialog).getByText('+ 21 more')).toBeInTheDocument();
    const toggle = within(dialog).getByRole('button', { name: /4 left out/ });
    expect(toggle).toHaveAttribute('aria-expanded', 'false');
    await user.click(toggle);
    expect(toggle).toHaveAttribute('aria-expanded', 'true');

    const reasons = within(dialog).getByRole('list', { name: 'Why they are left out' });
    expect(within(reasons).getByText('No email').parentElement).toHaveTextContent('No email2');
    expect(within(reasons).getByText('Do not contact').parentElement).toHaveTextContent('Do not contact1');
    expect(within(reasons).getByText('Unsubscribed or bounced').parentElement).toHaveTextContent('Unsubscribed or bounced1');
    expect(within(reasons).queryByText('Same email as another')).not.toBeInTheDocument();

    const people = within(dialog).getByRole('list', { name: 'Left out' });
    expect(within(people).getByText('Bruno Keller').closest('li')).toHaveTextContent('Do not contact');
    expect(within(people).getByText('Eva Roth').closest('li')).toHaveTextContent('No email');
  });

  it("previews the server's email for the first lead it goes to, in a sandbox, at either width", async () => {
    serve();
    const user = userEvent.setup();
    await open(user);
    const frame = await toEmail(user);

    expect(frame).toHaveAttribute('sandbox', '');
    expect(frame.getAttribute('srcdoc')).toContain('Bonjour Léa,');
    expect(screen.getByText('Léa, prenons rendez-vous')).toBeInTheDocument();
    expect(screen.getByText('RDV-7K2Q')).toBeInTheDocument();
    // The Invitation, in French (the workspace's language), with the lead's link for the server to fill in.
    const sent = asked.preview[0]!;
    expect(sent).toMatchObject({ language: 'fr', subject: 'Le {{workspace}} arrive.', sampleLeadId: LEA });
    expect(String(sent.html)).toContain('<html lang="fr"');
    expect(String(sent.html)).toContain('href="{{bookingUrl}}"');
    expect(String(sent.html)).toContain('Le {{workspace}} <em style="font-style:italic;color:#E8846A;">arrive.</em>');
    expect(String(sent.html)).toContain('>Prendre rendez-vous</a>');
    // Nobody saved an invitation yet: dressed as the welcome letter, with its cover, its two
    // photos, and its light logo on the green footer. The header's logo and the QR code are not its to give.
    await waitFor(() => expect(String(last(asked.preview)?.html)).toContain('src="https://img.example/hero.jpg"'), { timeout: 3000 });
    const dressed = String(last(asked.preview)?.html);
    expect(dressed).toContain('src="https://img.example/pool.jpg"');
    expect(dressed).toContain('src="https://img.example/salon.jpg"');
    expect(dressed).toContain('<img src="https://img.example/logo.png" width="62"');
    expect(dressed).not.toContain('class="qr-col"');
    expect(screen.getByRole('radio', { name: /Invitation/ })).toHaveAttribute('aria-checked', 'true');
    expect(screen.getByRole('button', { name: 'Cover: change the image' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Monogram: change the image' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Logo: choose an image' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'QR code: choose an image' })).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Mobile' }));
    expect(screen.getByRole('button', { name: 'Mobile' })).toHaveAttribute('aria-pressed', 'true');
    expect(screen.getByTitle('Email preview')).toHaveStyle({ width: '375px' });

    // In English, the words that came with it are in English too.
    await user.click(screen.getByRole('button', { name: 'EN' }));
    await waitFor(() => expect(last(asked.preview)).toMatchObject({ language: 'en', subject: '{{workspace}} is coming.' }), { timeout: 3000 });
    expect(String(last(asked.preview)?.html)).toContain('The founding circle is <em style="font-style:italic;color:#9C8EB9;">almost complete.</em>');
    expect(String(last(asked.preview)?.html)).toContain('src="https://img.example/hero.jpg"');
    expect(screen.getByLabelText('Button')).toHaveValue('Book a meeting');
  });

  it('writes the Invitation’s words in its boxes, and leaves out what is emptied', async () => {
    serve();
    const user = userEvent.setup();
    await open(user);
    await toEmail(user);

    // Every word of the letter has its box, in the designer's words to start with.
    expect(screen.getByLabelText('Preview line')).toHaveValue('À La Croix-sur-Lutry, un nouveau club privé prend forme. Le cercle des membres fondateurs est presque complet.');
    expect(screen.getByLabelText('Small heading')).toHaveValue('Club privé');
    expect(screen.getByLabelText('Title')).toHaveValue('Le {{workspace}}');
    expect(screen.getByLabelText('Then, in coral')).toHaveValue('arrive.');
    expect(screen.getByLabelText('Badge')).toHaveValue('Avant le nouvel an');
    expect(screen.getByLabelText('Small heading of the block')).toHaveValue('Devenir membre fondateur');
    expect(screen.getByLabelText('Then, in lavender')).toHaveValue('est presque complet.');
    expect(screen.getByLabelText('Three points')).toHaveValue('Places limitées\nTarifs fondateurs\nAvantages exclusifs');
    expect(screen.getByLabelText('Under the QR code')).toHaveValue('Scannez pour\nréserver');
    expect(screen.getByLabelText('Signature')).toHaveValue('— L’équipe {{workspace}}');
    expect(screen.getByLabelText('Footer lines')).toHaveValue('{{workspace}} · La Croix-sur-Lutry · Vaud, Suisse\nExploité par BonApp Group SA');
    // What the old letter had and this one does not is gone.
    expect(screen.queryByLabelText('Greeting')).not.toBeInTheDocument();
    expect(screen.queryByRole('switch', { name: 'Show how it works' })).not.toBeInTheDocument();

    // Typed, a word is in the letter the server is asked to render; emptied, its part is left out.
    const badge = screen.getByLabelText('Badge');
    await user.clear(badge);
    await waitFor(() => expect(String(last(asked.preview)?.html)).not.toContain('BADGE'), { timeout: 3000 });
    await user.type(badge, 'Dernières places');
    await waitFor(() => expect(String(last(asked.preview)?.html)).toContain('>Dernières places</span>'), { timeout: 3000 });
  });

  it('starts from the invitation the workspace saved, in either language, and can go back to the original words', async () => {
    serve({ letter: SAVED });
    const user = userEvent.setup();
    await open(user);
    await toEmail(user);

    // Its subject, its words and its images: not the built-in ones, and not the welcome letter's.
    await waitFor(() => expect(last(asked.preview)).toMatchObject({ language: 'fr', subject: 'Votre invitation au {{workspace}}' }), { timeout: 3000 });
    const french = String(last(asked.preview)?.html);
    expect(french).toContain('Bienvenue au {{workspace}} <em');
    expect(french).toContain('>Réserver une visite</a>');
    expect(french).toContain('<img src="https://img.example/saved-logo.png" width="304"');
    expect(french).toContain('src="https://img.example/saved-cover.jpg"');
    expect(french).toContain('src="https://img.example/saved-qr.png"');
    // It saved no photos and no monogram: the welcome letter's do not come back in their place.
    expect(french).not.toContain('https://img.example/hero.jpg');
    expect(french).not.toContain('https://img.example/pool.jpg');
    expect(french).not.toContain('https://img.example/logo.png');
    expect(screen.getByRole('button', { name: 'Monogram: choose an image' })).toBeInTheDocument();
    // The logo is shown whole, on the card's cream: filling its box as a photo does, a wide logo would lose its ends.
    expect(screen.getByRole('button', { name: 'Logo: change the image' }).querySelector('img')).toHaveClass('object-contain');
    expect(screen.getByRole('button', { name: 'Cover: change the image' }).querySelector('img')).toHaveClass('object-cover');
    expect(screen.getByLabelText('Subject')).toHaveValue('Votre invitation au {{workspace}}');
    expect(screen.getByLabelText('Title')).toHaveValue('Bienvenue au {{workspace}}');

    // In English, the words it saved for English.
    await user.click(screen.getByRole('button', { name: 'EN' }));
    await waitFor(() => expect(last(asked.preview)).toMatchObject({ language: 'en', subject: 'Your invitation to {{workspace}}' }), { timeout: 3000 });
    expect(String(last(asked.preview)?.html)).toContain('>Reserve a visit</a>');
    expect(String(last(asked.preview)?.html)).toContain('src="https://img.example/saved-cover.jpg"');
    expect(screen.getByLabelText('Button')).toHaveValue('Reserve a visit');

    // Back to the designer's words, for this language: asked first, the images kept, nothing saved.
    // The test DOM has no confirm of its own.
    const confirm = vi.fn(() => false);
    Object.defineProperty(window, 'confirm', { value: confirm, configurable: true, writable: true });
    await user.click(screen.getByRole('button', { name: /Back to the original words/ }));
    expect(confirm).toHaveBeenCalledTimes(1);
    expect(screen.getByLabelText('Button')).toHaveValue('Reserve a visit');
    confirm.mockReturnValue(true);
    await user.click(screen.getByRole('button', { name: /Back to the original words/ }));
    expect(screen.getByLabelText('Button')).toHaveValue('Book a meeting');
    expect(screen.getByLabelText('Subject')).toHaveValue('{{workspace}} is coming.');
    expect(screen.getByRole('button', { name: /Back to the original words/ })).toBeDisabled();
    await waitFor(() => expect(last(asked.preview)).toMatchObject({ language: 'en', subject: '{{workspace}} is coming.' }), { timeout: 3000 });
    expect(String(last(asked.preview)?.html)).toContain('src="https://img.example/saved-cover.jpg"');
    expect(asked.letter).toHaveLength(0);
  });

  it('saves the letter as the workspace’s own: the language on screen as written, the other as it was, and the images', async () => {
    serve({ letter: SAVED });
    const user = userEvent.setup();
    await open(user);
    await toEmail(user);
    await waitFor(() => expect(screen.getByLabelText('Button')).toHaveValue('Réserver une visite'), { timeout: 3000 });

    const button = screen.getByLabelText('Button');
    await user.clear(button);
    await user.type(button, 'Venir nous voir');
    const subject = screen.getByLabelText('Subject');
    await user.clear(subject);
    await user.type(subject, 'Une invitation');
    expect(asked.letter).toHaveLength(0);

    await user.click(screen.getByRole('button', { name: /Save as our invitation/ }));
    expect(await screen.findByText('Saved')).toBeInTheDocument();
    expect(screen.getByText('Saved')).toHaveAttribute('aria-live', 'polite');
    expect(asked.letter).toHaveLength(1);
    const written = JSON.parse(asked.letter[0]!.letter!) as Record<string, Record<string, unknown>>;
    expect(written.v).toBe(2);
    // French, on screen, as it is written now.
    expect(written.fr).toEqual({
      ...defaultWords('fr'), subject: 'Une invitation', title: 'Bienvenue au {{workspace}}', button: 'Venir nous voir',
    });
    // English, not on screen, as it was last saved.
    expect(written.en).toEqual({ ...defaultWords('en'), subject: 'Your invitation to {{workspace}}', button: 'Reserve a visit' });
    expect(written.images).toEqual(SAVED_IMAGES);
    // Nothing was sent by it.
    expect(asked.send).toHaveLength(0);
    expect(asked.test).toHaveLength(0);

    // Changed again, it is no longer what was saved.
    await user.type(screen.getByLabelText('Button'), ' !');
    expect(screen.queryByText('Saved')).not.toBeInTheDocument();
  });

  it('saves a first invitation from the built-in one, and says why when the server refuses it', async () => {
    serve();
    const user = userEvent.setup();
    await open(user);
    await toEmail(user);
    await waitFor(() => expect(String(last(asked.preview)?.html)).toContain('src="https://img.example/hero.jpg"'), { timeout: 3000 });

    await user.click(screen.getByRole('button', { name: /Save as our invitation/ }));
    expect(await screen.findByText('Saved')).toBeInTheDocument();
    const written = JSON.parse(asked.letter[0]!.letter!) as Record<string, unknown>;
    // Both languages as they come, and the welcome letter's images the first invitation wore.
    expect(written).toEqual({
      v: 2,
      images: {
        logo: null, cover: 'https://img.example/hero.jpg', photos: ['https://img.example/pool.jpg', 'https://img.example/salon.jpg'],
        monogram: 'https://img.example/logo.png', qr: null,
      },
      fr: defaultWords('fr'),
      en: defaultWords('en'),
    });

    server.use(http.put(`${API}/letter`, () => HttpResponse.json(
      { title: 'Bad Request', status: 400, detail: 'The letter is too long to keep.', errorCode: 'Newsletter.Letter' },
      { status: 400, headers: { 'Content-Type': 'application/problem+json' } },
    )));
    await user.type(screen.getByLabelText('Title'), ' !');
    await user.click(screen.getByRole('button', { name: /Save as our invitation/ }));
    expect(await screen.findByText('The letter is too long to keep.')).toHaveAttribute('aria-live', 'polite');
    expect(screen.queryByText('Saved')).not.toBeInTheDocument();
  });

  it('works as before with a server that keeps no letter yet', async () => {
    serve({ letter: 'missing' });
    const user = userEvent.setup();
    await open(user);
    const frame = await toEmail(user);

    // The built-in Invitation, dressed as the welcome letter, previewed and ready to test.
    expect(frame.getAttribute('srcdoc')).toContain('Bonjour Léa,');
    expect(asked.preview[0]).toMatchObject({ language: 'fr', subject: 'Le {{workspace}} arrive.' });
    await waitFor(() => expect(String(last(asked.preview)?.html)).toContain('src="https://img.example/hero.jpg"'), { timeout: 3000 });
    expect(screen.getByLabelText('Button')).toHaveValue('Prendre rendez-vous');
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Next: review/ })).toBeEnabled();

    // Saving is what it cannot do yet, and it says so without breaking anything.
    await user.click(screen.getByRole('button', { name: /Save as our invitation/ }));
    expect(await screen.findByText('This server cannot keep your invitation yet. The letter still sends as it is written here.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Next: review/ })).toBeEnabled();
  });

  it('sends a test to the person asking, or to anyone typed, and says where it went', async () => {
    serve();
    const user = userEvent.setup();
    await open(user);
    await toEmail(user);

    expect(screen.getByLabelText(/Send a test to/)).toHaveValue('owner@pavillon46.ch');
    await user.click(screen.getByRole('button', { name: /Send test/ }));
    expect(await screen.findByText('Sent to owner@pavillon46.ch.')).toBeInTheDocument();
    expect(asked.test).toHaveLength(1);
    expect(asked.test[0]).toMatchObject({ language: 'fr', sampleLeadId: LEA, to: 'owner@pavillon46.ch' });

    // Or to anyone typed: a colleague, a second inbox.
    const to = screen.getByLabelText(/Send a test to/);
    await user.clear(to);
    await user.type(to, 'pierre@pavillon46.ch');
    await user.click(screen.getByRole('button', { name: /Send test/ }));
    expect(await screen.findByText('Sent to pierre@pavillon46.ch.')).toBeInTheDocument();
    expect(asked.test[1]).toMatchObject({ to: 'pierre@pavillon46.ch' });
  });

  it('sends after a confirm, once, and shows what went', async () => {
    serve();
    const user = userEvent.setup();
    await open(user);
    await toEmail(user);
    await user.click(screen.getByRole('button', { name: /Next: review/ }));

    await user.click(await screen.findByRole('button', { name: 'Send to 23 leads' }));
    expect(asked.send).toHaveLength(0);
    expect(screen.getByText('Send it now?')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /Yes, send/ }));

    expect(await screen.findByText('On its way')).toBeInTheDocument();
    const invited = screen.getByText('Invited').closest('div');
    expect(invited).toHaveTextContent('23');
    expect(screen.getByText('Left out').closest('div')).toHaveTextContent('4');
    expect(asked.send).toHaveLength(1);
    expect(asked.send[0]).toMatchObject({
      language: 'fr',
      subject: 'Le {{workspace}} arrive.',
      expectedRecipients: 23,
      audience: { includeStatuses: ['New', 'Contacted', 'Connected'], excludeStatuses: ['Lost / Not Interested'] },
    });
    expect(asked.send[0]?.sendId).toMatch(/^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/);
    expect(asked.send[0]?.html).toContain('{{bookingUrl}}');
  });

  it('starts the next newsletter from the saved invitation again, not from what was changed for the last', async () => {
    serve({ letter: SAVED });
    const user = userEvent.setup();
    await open(user);
    await toEmail(user);
    await waitFor(() => expect(screen.getByLabelText('Subject')).toHaveValue('Votre invitation au {{workspace}}'), { timeout: 3000 });

    // Changed for this send only: not saved.
    const subject = screen.getByLabelText('Subject');
    await user.clear(subject);
    await user.type(subject, 'Pour cette fois');
    await waitFor(() => expect(last(asked.preview)).toMatchObject({ subject: 'Pour cette fois' }), { timeout: 3000 });
    await waitFor(() => expect(screen.getByRole('button', { name: /Next: review/ })).toBeEnabled(), { timeout: 3000 });
    await user.click(screen.getByRole('button', { name: /Next: review/ }));
    await user.click(await screen.findByRole('button', { name: 'Send to 23 leads' }));
    await user.click(screen.getByRole('button', { name: /Yes, send/ }));
    expect(await screen.findByText('On its way')).toBeInTheDocument();
    expect(asked.send[0]).toMatchObject({ subject: 'Pour cette fois' });
    expect(asked.send[0]?.html).toContain('>Réserver une visite</a>');
    await user.click(screen.getByRole('button', { name: 'Done' }));
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());

    await user.click(screen.getByRole('button', { name: 'Invite to a meeting' }));
    await screen.findByRole('dialog', { name: 'Invite to a meeting' });
    await waitFor(() => expect(count()).toHaveTextContent('23 leads will receive it'), { timeout: 3000 });
    await toEmail(user);
    expect(screen.getByLabelText('Subject')).toHaveValue('Votre invitation au {{workspace}}');
    expect(screen.getByLabelText('Button')).toHaveValue('Réserver une visite');
    expect(asked.letter).toHaveLength(0);
  });

  it('says "already sent", not an error, when the server had sent it before', async () => {
    serve({
      send: () => HttpResponse.json({ id: 'n1', status: 'sent', recipients: 21, leftOut: 3, alreadySent: true, createdAtUtc: '2026-11-17T09:00:00Z' }),
    });
    const user = userEvent.setup();
    await open(user);
    await toEmail(user);
    await user.click(screen.getByRole('button', { name: /Next: review/ }));
    await user.click(await screen.findByRole('button', { name: 'Send to 23 leads' }));
    await user.click(screen.getByRole('button', { name: /Yes, send/ }));

    expect(await screen.findByText('Already sent')).toBeInTheDocument();
    expect(screen.getByText('Invited').closest('div')).toHaveTextContent('21');
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it("shows the server's refusal where it happened, and counts again when who it goes to changed", async () => {
    serve({
      send: () => HttpResponse.json(
        { title: 'Conflict', status: 409, detail: 'Who it goes to has changed since you confirmed: it would now go to 24 leads, not 23. Check the list and confirm again.', errorCode: 'Newsletter.Changed.Conflict' },
        { status: 409, headers: { 'Content-Type': 'application/problem+json' } },
      ),
    });
    const user = userEvent.setup();
    await open(user);
    await toEmail(user);
    await user.click(screen.getByRole('button', { name: /Next: review/ }));
    await user.click(await screen.findByRole('button', { name: 'Send to 23 leads' }));
    const counted = asked.audience.length;
    await user.click(screen.getByRole('button', { name: /Yes, send/ }));

    expect(await screen.findByRole('alert')).toHaveTextContent('Who it goes to has changed since you confirmed');
    expect(screen.queryByText('On its way')).not.toBeInTheDocument();
    await waitFor(() => expect(asked.audience.length).toBeGreaterThan(counted), { timeout: 3000 });
    // The same send is still the one confirmed next: the server had claimed nothing.
    expect(screen.getByRole('button', { name: 'Send to 23 leads' })).toBeInTheDocument();
  });

  it('says where to set the booking page up when there is none, and does not let an email that needs it go', async () => {
    serve({ setupOver: { bookingLinkAvailable: false, bookingProblem: 'There is no meeting booking page yet. Add it in Settings › Welcome & portal to give each lead a link to book.', bookingPageUrl: null } });
    server.use(http.post(`${API}/preview`, async ({ request }) => {
      asked.preview.push((await request.json()) as Record<string, unknown>);
      return HttpResponse.json(preview({ bookingProblem: 'There is no meeting booking page yet.' }));
    }));
    const user = userEvent.setup();
    const dialog = await open(user);

    expect(within(dialog).getByText('No booking link yet.')).toBeInTheDocument();
    expect(within(dialog).getByRole('link', { name: /Set it up/ })).toHaveAttribute('href', '/settings?tab=welcome');

    await toEmail(user);
    expect(await screen.findByText('There is no meeting booking page yet.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Next: review/ })).toBeDisabled();
    expect(screen.getByRole('button', { name: /Send test/ })).toBeDisabled();
  });
});
