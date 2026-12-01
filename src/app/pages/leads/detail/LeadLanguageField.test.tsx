// A lead's communication language, on its page: always one shown (the workspace's, marked
// as the default, when nobody chose one), changed in one step, and only seen by someone who
// may not edit.
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';

const welcome = vi.hoisted(() => ({ language: 'fr' as 'fr' | 'en' }));
vi.mock('@/app/api/onboarding', async (original) => ({
  ...(await original<typeof import('@/app/api/onboarding')>()),
  getOnboardingSettings: async () => ({
    hasSecret: false, enabled: false, defaultLanguage: welcome.language, addToClubMembers: true, configured: false, cadenceFields: [], receiverFields: [],
  }),
}));
vi.mock('sonner', () => ({ toast: { success: vi.fn(), error: vi.fn() } }));

const { LeadLanguageField } = await import('./LeadLanguageField');
const { forgetWorkspaceLeadLanguage, leadLanguage, followsWorkspace } = await import('../leadLanguage');

beforeEach(() => {
  forgetWorkspaceLeadLanguage();
  welcome.language = 'fr';
});

describe("a lead's communication language", () => {
  it("shows the workspace's language, marked as the default, for a lead nobody chose one for", async () => {
    render(<LeadLanguageField lead={{ id: 'l1' }} save={vi.fn()} />);
    const select = screen.getByRole('combobox', { name: 'Communication language' });
    await waitFor(() => expect(select).toHaveValue('fr'));
    expect(screen.getByRole('option', { name: 'Français (default)' })).toBeInTheDocument();
    expect(screen.getByRole('option', { name: 'English' })).toBeInTheDocument();
    expect(screen.getByRole('option', { name: 'Deutsch' })).toBeInTheDocument();
    expect(select).toHaveAccessibleDescription(/Nobody has chosen one for them yet/);
  });

  it('follows a workspace that welcomes in English', async () => {
    welcome.language = 'en';
    render(<LeadLanguageField lead={{ id: 'l1' }} save={vi.fn()} />);
    await waitFor(() => expect(screen.getByRole('combobox', { name: 'Communication language' })).toHaveValue('en'));
    expect(screen.getByRole('option', { name: 'English (default)' })).toBeInTheDocument();
  });

  it('saves the one picked, and says emails go out in it', async () => {
    const save = vi.fn(async () => true);
    const user = userEvent.setup();
    render(<LeadLanguageField lead={{ id: 'l1', language: 'en' }} save={save} />);
    const select = screen.getByRole('combobox', { name: 'Communication language' });
    expect(select).toHaveValue('en');
    expect(select).toHaveAccessibleDescription(/Emails to them go out in it/);

    await user.selectOptions(select, 'de');
    expect(save).toHaveBeenCalledWith('de');
  });

  it('is shown, and cannot be changed, by someone who may only read', async () => {
    render(<LeadLanguageField lead={{ id: 'l1', language: 'de' }} readOnly save={vi.fn()} />);
    const select = screen.getByRole('combobox', { name: 'Communication language' });
    expect(select).toHaveValue('de');
    expect(select).toBeDisabled();
  });

  it("reads a lead's language, and the workspace's for one with none or one Cadence does not write in", () => {
    expect(leadLanguage({ language: 'en' }, 'fr')).toBe('en');
    expect(leadLanguage({ language: 'fr-CH' }, 'en')).toBe('fr');
    expect(leadLanguage({}, 'en')).toBe('en');
    expect(leadLanguage({ language: 'it' }, 'fr')).toBe('fr');
    expect(followsWorkspace({ language: '' })).toBe(true);
    expect(followsWorkspace({ language: 'de' })).toBe(false);
  });
});
