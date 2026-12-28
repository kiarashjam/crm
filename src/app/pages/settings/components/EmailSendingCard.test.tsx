// The workspace's own sending address is used only once the mail service has verified
// its domain. The card says which address email really goes out from, and does not
// claim the saved one is used before it is.

import { beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { EmailSending, EmailSuppression, Organization } from '@/app/api/organizations';

const state = vi.hoisted(() => ({
  org: null as Organization | null,
  demo: false,
  sender: null as EmailSending | null,
  suppressions: [] as EmailSuppression[],
  get: vi.fn(),
  update: vi.fn(),
  lift: vi.fn(),
}));
vi.mock('@/app/contexts/OrgContext', () => ({ useOrg: () => ({ currentOrg: state.org }) }));
vi.mock('@/app/api/apiClient', () => ({ servesDemoData: () => state.demo }));
vi.mock('@/app/api/organizations', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@/app/api/organizations')>()),
  getEmailSending: (...args: unknown[]) => state.get(...args),
  updateEmailSending: (...args: unknown[]) => state.update(...args),
  getEmailSuppressions: async () => state.suppressions,
  liftEmailSuppression: (...args: unknown[]) => state.lift(...args),
}));
const toast = vi.hoisted(() => ({ success: vi.fn(), error: vi.fn() }));
vi.mock('sonner', () => ({ toast }));

const { EmailSendingCard } = await import('./EmailSendingCard');

const workspace = (over: Partial<Organization> = {}): Organization => ({
  id: 'org-1', name: 'Acme', ownerUserId: 'me', isOwner: true, role: 0, ...over,
});

beforeEach(() => {
  state.org = workspace();
  state.demo = false;
  state.sender = { sendingAddress: null, verified: false, sharedAddress: 'info@pavillon46.ch', repliesCaptured: false };
  state.get.mockReset();
  state.get.mockImplementation(async () => state.sender);
  state.update.mockReset();
  state.suppressions = [];
  state.lift.mockReset();
  toast.success.mockReset();
  toast.error.mockReset();
});

describe('the workspace email sender', () => {
  it('says the shared address is used until the domain is verified, and saves what the owner types', async () => {
    state.update.mockResolvedValue({ sendingAddress: 'hello@acme.example', verified: false, sharedAddress: 'info@pavillon46.ch', repliesCaptured: false });
    const user = userEvent.setup();
    render(<EmailSendingCard />);

    expect(await screen.findByText('Acme <info@pavillon46.ch>')).toBeTruthy();
    expect(screen.getByText(/Until the workspace has an address of its own, a reply reaches the person who wrote it/)).toBeTruthy();
    expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();
    await user.type(screen.getByLabelText('The workspace’s own sending address'), 'hello@acme.example');
    await user.click(screen.getByRole('button', { name: 'Save' }));

    await waitFor(() => expect(state.update).toHaveBeenCalledWith('org-1', 'hello@acme.example'));
    const notYet = await screen.findByText(/Not used yet: acme\.example has not been verified/);
    // A domain is switched on for one workspace (another may name the same domain), so
    // the owner is given the id to pass on to whoever runs Cadence.
    expect(notYet.textContent).toMatch(/switches it on for this workspace, whose id is org-1\./);
    expect(screen.getByText('Acme <info@pavillon46.ch>')).toBeTruthy();
    expect(toast.success).toHaveBeenCalledWith('Saved. Email still goes out from info@pavillon46.ch until acme.example is verified.');
    // Replies go to it straight away: only the From address waits for the domain.
    expect(screen.getByText(/never to one person’s own inbox/).textContent).toContain('Replies go to hello@acme.example');
  });

  it('shows the workspace address once it is verified, and that replies come back', async () => {
    state.sender = { sendingAddress: 'hello@acme.example', verified: true, sharedAddress: 'info@pavillon46.ch', repliesCaptured: true };
    render(<EmailSendingCard />);

    expect(await screen.findByText('Acme <hello@acme.example>')).toBeTruthy();
    expect(screen.getByText(/acme\.example is verified with the mail service/)).toBeTruthy();
    expect(screen.getByText(/comes back onto the record’s timeline/)).toBeTruthy();
    expect(screen.getByText(/never to one person’s own inbox/).textContent).toContain('Replies go to hello@acme.example');
  });

  it('lets a member read it but not change it', async () => {
    state.org = workspace({ isOwner: false, role: 1 });
    render(<EmailSendingCard />);

    expect(await screen.findByText("Changing this takes managing the workspace's settings, which the owner and managers have.")).toBeTruthy();
    expect(screen.getByLabelText('The workspace’s own sending address')).toBeDisabled();
    expect(screen.queryByRole('button', { name: 'Save' })).toBeNull();
  });

  it('lists the addresses the mail service reported, and lets a manager email one again', async () => {
    state.org = workspace({ isOwner: false, role: 2 });
    state.suppressions = [{ id: 's1', email: 'jean@example.ch', reason: 'bounced', detail: '550 no such user', createdAtUtc: '2026-11-03T09:00:00Z' }];
    state.lift.mockResolvedValue(undefined);
    const user = userEvent.setup();
    render(<EmailSendingCard />);

    expect(await screen.findByText('jean@example.ch')).toBeTruthy();
    expect(screen.getByText(/^bounced on/)).toBeTruthy();
    expect(screen.getByText('550 no such user')).toBeTruthy();
    await user.click(screen.getByRole('button', { name: 'Email it again' }));

    await waitFor(() => expect(state.lift).toHaveBeenCalledWith('org-1', 's1'));
    await waitFor(() => expect(screen.queryByText('jean@example.ch')).toBeNull());
    expect(toast.success).toHaveBeenCalledWith('jean@example.ch can be emailed again.');
  });

  it('shows a rep the list without the way to lift it', async () => {
    state.org = workspace({ isOwner: false, role: 1 });
    state.suppressions = [{ id: 's1', email: 'jean@example.ch', reason: 'spam_report', detail: null, createdAtUtc: '2026-11-03T09:00:00Z' }];
    render(<EmailSendingCard />);

    expect(await screen.findByText(/marked this workspace’s email as spam/)).toBeTruthy();
    expect(screen.queryByRole('button', { name: 'Email it again' })).toBeNull();
  });

  it('shows nothing in demo mode, which sends no email', () => {
    state.demo = true;
    const { container } = render(<EmailSendingCard />);

    expect(container.innerHTML).toBe('');
    expect(state.get).not.toHaveBeenCalled();
  });
});
