// Welcome & portal settings: someone who may change them gets the editor, and someone who
// may not is told why and who can, rather than shown greyed-out fields and nothing else.
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import type { Organization } from '@/app/api/organizations';

vi.mock('@/app/hooks/useMotionPreference', () => ({ useMotionPreference: () => true }));
vi.mock('@/app/components/LoadingOverlay', () => ({ usePageLoading: () => {} }));
vi.mock('@/app/api/apiClient', async (original) => ({
  ...(await original<typeof import('@/app/api/apiClient')>()),
  servesDemoData: () => false,
}));
vi.mock('@/app/hooks/queries/records', () => ({
  useOrgMembers: () => ({
    data: [
      { userId: 'o', name: 'Anna Keller', email: 'anna@example.ch', role: 0 },
      { userId: 'm', name: 'Beat Meier', email: 'beat@example.ch', role: 2, permissions: ['settings.manage', 'records.edit'] },
      { userId: 'r', name: 'Kia', email: 'kia@example.ch', role: 1, permissions: ['records.edit'] },
    ],
  }),
}));
const api = vi.hoisted(() => ({
  emailHtml: null as string | null,
  /** The welcome email in each language, as a server that knows languages sends it; null: one from before. */
  emails: null as Array<{ language: string; subject?: string | null; html?: string | null }> | null,
  saved: [] as Array<Record<string, unknown>>,
  tests: [] as Array<Record<string, unknown>>,
  previews: [] as Array<Record<string, unknown>>,
}));
vi.mock('@/app/lib/auth', async (original) => ({
  ...(await original<typeof import('@/app/lib/auth')>()),
  getCurrentUser: () => ({ id: 'o', name: 'Anna Keller', email: 'anna@example.ch' }),
}));
vi.mock('@/app/api/onboarding', async (original) => ({
  ...(await original<typeof import('@/app/api/onboarding')>()),
  getOnboardingSettings: async () => ({
    webhookUrl: 'https://portal.example.ch/api/integrations/cadence/onboarding', hasSecret: true, secretHint: 'ab12', enabled: true,
    emailSubject: null, emailHtml: api.emailHtml, defaultLanguage: 'fr', addToClubMembers: true, configured: true,
    cadenceFields: ['firstName', 'lastName'], receiverFields: ['setPasswordUrl'],
    ...(api.emails ? { emails: api.emails } : {}),
  }),
  saveOnboardingSettings: async (request: Record<string, unknown>) => {
    api.saved.push(request);
    return {
      webhookUrl: request.webhookUrl, hasSecret: true, secretHint: 'ab12', enabled: request.enabled, emailSubject: request.emailSubject,
      emailHtml: request.emailHtml, defaultLanguage: request.defaultLanguage, addToClubMembers: request.addToClubMembers, configured: true,
      cadenceFields: ['firstName', 'lastName'], receiverFields: ['setPasswordUrl'],
      ...(api.emails ? { emails: (request.emails as typeof api.emails ?? []).filter((e) => e.subject || e.html) } : {}),
    };
  },
  sendOnboardingTestEmail: async (request: Record<string, unknown>) => {
    api.tests.push(request);
    return { to: request.to, status: 'sent' };
  },
  previewOnboarding: async (request: Record<string, unknown>) => {
    api.previews.push(request);
    return { subject: 'Bienvenue', html: '<p>Hi</p>', usesReceiverDesign: true, unknown: [] };
  },
  testOnboardingPortal: async () => ({
    ok: true, statusCode: 200,
    callbackProblem: 'The portal reports back only to an https address on the internet, and this CRM\'s address is http://localhost:5160.',
  }),
}));

const { WelcomePortalSection } = await import('./WelcomePortalSection');
const { buildSimpleHtml, simpleDefaults } = await import('@/app/components/onboarding/simpleEmail');

beforeEach(() => {
  api.emailHtml = null;
  api.emails = null;
  api.saved = [];
  api.tests = [];
  api.previews = [];
  vi.stubGlobal('confirm', vi.fn(() => true));
});

const org = (access: Partial<Organization>): Organization =>
  ({ id: 'org-a', name: 'Pavillon 46', ownerUserId: 'o', isOwner: false, role: 1, ...access }) as Organization;

describe('Welcome & portal settings', () => {
  it('lets someone who manages settings change them', async () => {
    render(<MemoryRouter><WelcomePortalSection currentOrg={org({ isOwner: true, role: 0 })} /></MemoryRouter>);
    expect(await screen.findByRole('radio', { name: /Portal design/ })).toHaveAttribute('aria-checked', 'true');
    fireEvent.click(screen.getByRole('radio', { name: /HTML/ }));
    expect(screen.getByLabelText('HTML')).toBeEnabled();
    expect(screen.queryByText(/not change them/)).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Make a new one/ })).toBeInTheDocument();
  });

  it('says when there are unsaved changes, and takes them back on Discard', async () => {
    render(<MemoryRouter><WelcomePortalSection currentOrg={org({ isOwner: true, role: 0 })} /></MemoryRouter>);
    const subject = await screen.findByLabelText('Subject');
    expect(screen.getByText('All changes saved')).toBeInTheDocument();
    fireEvent.change(subject, { target: { value: 'Welcome, {{firstName}}' } });
    expect(screen.getByText('Unsaved changes')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /Discard/ }));
    expect(subject).toHaveValue('');
    expect(screen.getByText('All changes saved')).toBeInTheDocument();
  });

  it('warns that a <style> block is removed before sending', async () => {
    render(<MemoryRouter><WelcomePortalSection currentOrg={org({ isOwner: true, role: 0 })} /></MemoryRouter>);
    fireEvent.click(await screen.findByRole('radio', { name: /HTML/ }));
    const html = screen.getByLabelText('HTML');
    fireEvent.change(html, { target: { value: '<p>Hi</p>' } });
    expect(screen.queryByText(/block\. The portal removes it/)).not.toBeInTheDocument();
    // Words about a <style> block in a comment are not one.
    fireEvent.change(html, { target: { value: '<!-- the portal removes <style> blocks --><p>Hi</p>' } });
    expect(screen.queryByText(/block\. The portal removes it/)).not.toBeInTheDocument();
    fireEvent.change(html, { target: { value: '<html><head><style>@media (max-width:600px){.col{display:block}}</style></head><body>Hi</body></html>' } });
    expect(screen.getByText(/block\. The portal removes it/)).toBeInTheDocument();
  });

  it('says when the portal could not report back, though the test went through', async () => {
    render(<MemoryRouter><WelcomePortalSection currentOrg={org({ isOwner: true, role: 0 })} /></MemoryRouter>);
    fireEvent.click(await screen.findByRole('button', { name: /Test the connection/ }));
    expect(await screen.findByRole('alert')).toHaveTextContent(/could not report back.*https address/);
  });

  it('shows the preview at a phone\'s width on request', async () => {
    render(<MemoryRouter><WelcomePortalSection currentOrg={org({ isOwner: true, role: 0 })} /></MemoryRouter>);
    const phone = await screen.findByRole('button', { name: /Phone/ });
    expect(phone).toHaveAttribute('aria-pressed', 'false');
    fireEvent.click(phone);
    expect(phone).toHaveAttribute('aria-pressed', 'true');
    expect(await screen.findByTitle('Email preview')).toHaveStyle({ width: '375px' });
  });

  it("tells someone who may not why, and who can", async () => {
    render(<MemoryRouter><WelcomePortalSection currentOrg={org({ permissions: ['records.edit'] })} /></MemoryRouter>);
    expect(await screen.findByText('You can see these settings, but not change them.')).toBeInTheDocument();
    expect(screen.getByRole('status')).toHaveTextContent('which Anna Keller and Beat Meier have');
    expect(screen.getByRole('link', { name: /Settings › Team/ })).toHaveAttribute('href', '/settings?tab=organization');
    expect(screen.getByLabelText('Subject')).toBeDisabled();
    expect(screen.getByRole('radio', { name: /Simple/ })).toBeDisabled();
    expect(screen.queryByRole('button', { name: /Make a new one/ })).not.toBeInTheDocument();
  });
  it('writes the email in the simple editor, and a field button adds to the box last typed in', async () => {
    render(<MemoryRouter><WelcomePortalSection currentOrg={org({ isOwner: true, role: 0 })} /></MemoryRouter>);
    fireEvent.click(await screen.findByRole('radio', { name: /Simple/ }));
    expect(screen.getByLabelText('Heading')).toHaveValue('Bienvenue, {{firstName}}');

    const message = screen.getByLabelText('Message');
    fireEvent.change(message, { target: { value: 'Bonjour ' } });
    fireEvent.focus(message);
    (message as HTMLTextAreaElement).setSelectionRange(8, 8);
    fireEvent.click(screen.getByRole('button', { name: /Last name/ }));
    await waitFor(() => expect(screen.getByLabelText('Message')).toHaveValue('Bonjour {{lastName}}'));

    fireEvent.click(screen.getByRole('button', { name: /^Save$/ }));
    await waitFor(() => expect(api.saved).toHaveLength(1));
    const html = String(api.saved[0]?.emailHtml);
    expect(html).toContain('<p style="margin:0 0 16px;font:15px/1.65 Helvetica,Arial,sans-serif;color:#44403c">Bonjour {{lastName}}</p>');
    expect(html).toContain('href="{{setPasswordUrl}}"');
  });

  it('opens a simple email in the simple editor, and HTML of your own in the HTML one', async () => {
    api.emailHtml = buildSimpleHtml({ ...simpleDefaults('en'), heading: 'Hello {{firstName}}' });
    const { unmount } = render(<MemoryRouter><WelcomePortalSection currentOrg={org({ isOwner: true, role: 0 })} /></MemoryRouter>);
    expect(await screen.findByLabelText('Heading')).toHaveValue('Hello {{firstName}}');
    expect(screen.getByRole('radio', { name: /Simple/ })).toHaveAttribute('aria-checked', 'true');
    unmount();

    api.emailHtml = '<p>My own</p>';
    render(<MemoryRouter><WelcomePortalSection currentOrg={org({ isOwner: true, role: 0 })} /></MemoryRouter>);
    expect(await screen.findByLabelText('HTML')).toHaveValue('<p>My own</p>');
  });

  it('sends a test of the email as it stands to the address given', async () => {
    render(<MemoryRouter><WelcomePortalSection currentOrg={org({ isOwner: true, role: 0 })} /></MemoryRouter>);
    const to = await screen.findByLabelText(/Send a test email/);
    expect(to).toHaveValue('anna@example.ch');
    fireEvent.change(to, { target: { value: 'sarah@pavillon46.ch' } });
    fireEvent.click(screen.getByRole('radio', { name: /Simple/ }));
    // The preview has come back with nothing unfilled, so the test may go.
    await screen.findByTitle('Email preview');
    fireEvent.click(screen.getByRole('button', { name: /Send test email/ }));

    const result = await screen.findByText(/Sent to sarah@pavillon46\.ch/);
    expect(within(result).queryByRole('alert')).not.toBeInTheDocument();
    expect(api.tests).toHaveLength(1);
    expect(api.tests[0]).toMatchObject({ to: 'sarah@pavillon46.ch', name: 'Camille Laurent', language: 'fr' });
    expect(String(api.tests[0]?.emailHtml)).toContain('Choisir mon mot de passe');
    expect(api.saved).toHaveLength(0);
  });

  it('previews and tests the email as typed, not the saved one, when the portal\'s design is chosen or the subject cleared', async () => {
    api.emails = [{ language: 'fr', subject: 'Bienvenue, {{firstName}}', html: '<p>Bonjour</p>' }];
    render(<MemoryRouter><WelcomePortalSection currentOrg={org({ isOwner: true, role: 0 })} /></MemoryRouter>);
    const latest = () => api.previews[api.previews.length - 1];
    expect(await screen.findByLabelText('HTML')).toHaveValue('<p>Bonjour</p>');
    await waitFor(() => expect(latest()).toMatchObject({ language: 'fr', emailSubject: 'Bienvenue, {{firstName}}', emailHtml: '<p>Bonjour</p>' }));

    // "Portal design" clears the HTML. Left empty in a request, the server would put the saved
    // HTML back in its place, so the request says the email is given as it stands.
    fireEvent.click(screen.getByRole('radio', { name: /Portal design/ }));
    await waitFor(() => expect(latest()).toMatchObject({ emailSubject: 'Bienvenue, {{firstName}}', emailHtml: null, emailAsGiven: true }));

    // The same for a subject cleared: the default one, not the saved one.
    fireEvent.change(screen.getByLabelText('Subject'), { target: { value: '' } });
    await waitFor(() => expect(latest()).toMatchObject({ emailSubject: null, emailHtml: null, emailAsGiven: true }));

    // And the test email is that one, with nothing saved.
    fireEvent.click(screen.getByRole('button', { name: /Send test email/ }));
    await screen.findByText(/Sent to anna@example\.ch/);
    expect(api.tests[0]).toMatchObject({ language: 'fr', emailSubject: null, emailHtml: null, emailAsGiven: true });
    expect(api.saved).toHaveLength(0);
  });

  it('keeps the meeting booking page a lead newsletter links to, sent only when changed', async () => {
    render(<MemoryRouter><WelcomePortalSection currentOrg={org({ isOwner: true, role: 0 })} /></MemoryRouter>);
    const page = await screen.findByLabelText('Meeting booking page');
    expect(page).toHaveValue('');

    // Another change saved: the booking page is left as the server has it.
    fireEvent.change(screen.getByLabelText('Subject'), { target: { value: 'Bienvenue, {{firstName}}' } });
    fireEvent.click(screen.getByRole('button', { name: /^Save$/ }));
    await waitFor(() => expect(api.saved).toHaveLength(1));
    expect(api.saved[0]).not.toHaveProperty('bookingPageUrl');

    fireEvent.change(page, { target: { value: ' https://pavillon46.ch/rendez-vous ' } });
    expect(screen.getByText('Unsaved changes')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /^Save$/ }));
    await waitFor(() => expect(api.saved).toHaveLength(2));
    expect(api.saved[1]).toMatchObject({ bookingPageUrl: 'https://pavillon46.ch/rendez-vous' });
  });
  describe('in each language', () => {
    const french = { language: 'fr', subject: 'Bienvenue, {{firstName}}', html: '<p>Bonjour</p>' };

    it('shows which languages are written, and that one with none takes the default language\'s email', async () => {
      api.emails = [french];
      render(<MemoryRouter><WelcomePortalSection currentOrg={org({ isOwner: true, role: 0 })} /></MemoryRouter>);
      const frenchTab = await screen.findByRole('tab', { name: /Français/ });
      expect(frenchTab).toHaveAttribute('aria-selected', 'true');
      expect(frenchTab).toHaveTextContent('Default');
      expect(frenchTab).toHaveTextContent('Written');
      const englishTab = screen.getByRole('tab', { name: /English/ });
      expect(englishTab).toHaveTextContent('Uses French');

      fireEvent.click(englishTab);
      expect(englishTab).toHaveAttribute('aria-selected', 'true');
      expect(screen.getByText(/English-speaking members get the French email/)).toBeInTheDocument();
      expect(screen.getByLabelText('Subject')).toHaveValue('');
      // The preview shows what they get: the French email, filled in English.
      await waitFor(() => expect(api.previews[api.previews.length - 1]).toMatchObject({ language: 'en', emailSubject: french.subject, emailHtml: french.html }));
    });

    it('keeps each language\'s email apart, and saves them all', async () => {
      api.emails = [french];
      render(<MemoryRouter><WelcomePortalSection currentOrg={org({ isOwner: true, role: 0 })} /></MemoryRouter>);
      fireEvent.click(await screen.findByRole('tab', { name: /English/ }));
      fireEvent.change(screen.getByLabelText('Subject'), { target: { value: 'Welcome, {{firstName}}' } });
      expect(screen.getByRole('tab', { name: /English/ })).toHaveTextContent('Written');
      expect(screen.queryByText(/English-speaking members get the French email/)).not.toBeInTheDocument();

      fireEvent.click(screen.getByRole('tab', { name: /Français/ }));
      expect(screen.getByLabelText('Subject')).toHaveValue('Bienvenue, {{firstName}}');
      expect(screen.getByText('Unsaved changes')).toBeInTheDocument();

      fireEvent.click(screen.getByRole('button', { name: /^Save$/ }));
      await waitFor(() => expect(api.saved).toHaveLength(1));
      expect(api.saved[0]?.emails).toEqual([
        { language: 'fr', subject: 'Bienvenue, {{firstName}}', html: '<p>Bonjour</p>' },
        { language: 'en', subject: 'Welcome, {{firstName}}', html: null },
      ]);
      // A server from before languages still gets the default language's email.
      expect(api.saved[0]).toMatchObject({ emailSubject: 'Bienvenue, {{firstName}}', emailHtml: '<p>Bonjour</p>' });
      expect(await screen.findByText('All changes saved')).toBeInTheDocument();
    });

    it('starts a language from the default language\'s email, and tests it in that language', async () => {
      api.emails = [french];
      render(<MemoryRouter><WelcomePortalSection currentOrg={org({ isOwner: true, role: 0 })} /></MemoryRouter>);
      fireEvent.click(await screen.findByRole('tab', { name: /English/ }));
      fireEvent.click(screen.getByRole('button', { name: 'Start from the French email' }));
      expect(screen.getByLabelText('Subject')).toHaveValue('Bienvenue, {{firstName}}');
      expect(screen.getByLabelText('HTML')).toHaveValue('<p>Bonjour</p>');
      expect(screen.getByRole('tab', { name: /English/ })).toHaveTextContent('Written');

      fireEvent.change(screen.getByLabelText('Subject'), { target: { value: 'Welcome, {{firstName}}' } });
      await screen.findByTitle('Email preview');
      fireEvent.click(screen.getByRole('button', { name: /Send test email/ }));
      await screen.findByText(/Sent to anna@example\.ch/);
      expect(api.tests[0]).toMatchObject({ language: 'en', emailSubject: 'Welcome, {{firstName}}', emailHtml: '<p>Bonjour</p>' });
    });

    it('moves between the languages with the arrow keys', async () => {
      render(<MemoryRouter><WelcomePortalSection currentOrg={org({ isOwner: true, role: 0 })} /></MemoryRouter>);
      const frenchTab = await screen.findByRole('tab', { name: /Français/ });
      // Nothing written anywhere: both languages get the portal's design.
      expect(frenchTab).toHaveTextContent('Portal design');
      fireEvent.keyDown(frenchTab, { key: 'ArrowRight' });
      expect(screen.getByRole('tab', { name: /English/ })).toHaveAttribute('aria-selected', 'true');
      expect(screen.getByRole('tabpanel')).toHaveAttribute('aria-labelledby', 'welcome-language-en');
    });

    it('lets someone who may not change them look at each language, and nothing more', async () => {
      api.emails = [french];
      render(<MemoryRouter><WelcomePortalSection currentOrg={org({ permissions: ['records.edit'] })} /></MemoryRouter>);
      fireEvent.click(await screen.findByRole('tab', { name: /English/ }));
      expect(screen.getByText(/English-speaking members get the French email/)).toBeInTheDocument();
      expect(screen.getByLabelText('Subject')).toBeDisabled();
      await waitFor(() => expect(api.previews[api.previews.length - 1]).toMatchObject({ language: 'en', emailSubject: french.subject }));
      expect(screen.queryByRole('button', { name: /Start from/ })).not.toBeInTheDocument();
      expect(screen.queryByRole('button', { name: /^Save$/ })).not.toBeInTheDocument();

      fireEvent.click(screen.getByRole('tab', { name: /Français/ }));
      expect(screen.getByLabelText('Subject')).toHaveValue(french.subject);
    });
  });
});
