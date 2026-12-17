// When a lead may be converted is set once, in Settings › Team, by whoever manages the
// workspace's settings. Off is the default: a workspace that never set it converts as before.
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';

const state = vi.hoisted(() => ({
  org: null as null | {
    id: string; name: string; isOwner: boolean; role: number; permissions?: string[]; convertNeedsDeposit?: boolean; salesEnabled?: boolean;
  },
  demo: false,
}));
const refreshOrgs = vi.hoisted(() => vi.fn(async () => {}));
const updateOrganizationSettings = vi.hoisted(() => vi.fn(async () => ({})));
vi.mock('@/app/contexts/OrgContext', () => ({ useOrgOptional: () => ({ currentOrg: state.org, refreshOrgs }) }));
vi.mock('@/app/api/apiClient', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@/app/api/apiClient')>()),
  servesDemoData: () => state.demo,
}));
vi.mock('@/app/api/organizations', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@/app/api/organizations')>()),
  updateOrganizationSettings,
}));
const toast = vi.hoisted(() => ({ success: vi.fn(), error: vi.fn() }));
vi.mock('sonner', () => ({ toast }));

const { ConvertRuleCard } = await import('./ConvertRuleCard');

const theSwitch = () => screen.getByRole('switch', { name: /only after the signature and the deposit/i });

beforeEach(() => {
  state.org = { id: 'org-1', name: 'Pavillon 46', isOwner: true, role: 0 };
  state.demo = false;
  refreshOrgs.mockClear();
  updateOrganizationSettings.mockReset();
  updateOrganizationSettings.mockResolvedValue({});
  toast.success.mockClear();
  toast.error.mockClear();
});

describe('the "Converting a lead" setting', () => {
  it('is off for a workspace that never set it, with nothing to save', () => {
    render(<ConvertRuleCard />);
    expect(theSwitch()).toHaveAttribute('aria-checked', 'false');
    expect(screen.getByText(/can be converted at any time/i)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Save' })).toBeDisabled();
  });

  it('saves the rule for the workspace and reads the workspace again', async () => {
    render(<ConvertRuleCard />);
    fireEvent.click(theSwitch());
    expect(screen.getByText(/once its signature and its deposit are recorded/i)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));

    await waitFor(() => expect(updateOrganizationSettings).toHaveBeenCalledWith('org-1', { convertNeedsDeposit: true }));
    expect(refreshOrgs).toHaveBeenCalled();
    expect(toast.success).toHaveBeenCalled();
  });

  it('shows a rule that is on, and turns it off again', async () => {
    state.org = { ...state.org!, convertNeedsDeposit: true };
    render(<ConvertRuleCard />);
    expect(theSwitch()).toHaveAttribute('aria-checked', 'true');
    fireEvent.click(theSwitch());
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(updateOrganizationSettings).toHaveBeenCalledWith('org-1', { convertNeedsDeposit: false }));
  });

  it('says so, in its own words, when the server did not keep it', async () => {
    updateOrganizationSettings.mockRejectedValue(new Error('Internal Server Error'));
    const logged = vi.spyOn(console, 'error').mockImplementation(() => {});
    render(<ConvertRuleCard />);
    fireEvent.click(theSwitch());
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => expect(toast.error).toHaveBeenCalledWith('The setting was not saved.'));
    expect(toast.success).not.toHaveBeenCalled();
    logged.mockRestore();
  });

  it('is read-only without the permission to manage settings', () => {
    state.org = { id: 'org-1', name: 'Pavillon 46', isOwner: false, role: 1, permissions: ['records.edit'] };
    render(<ConvertRuleCard />);
    expect(theSwitch()).toBeDisabled();
    expect(screen.queryByRole('button', { name: 'Save' })).not.toBeInTheDocument();
    expect(screen.getByText(/Manage settings permission/)).toBeInTheDocument();
  });

  it('is not offered in a demo workspace, which has no server to keep it', () => {
    state.demo = true;
    const { container } = render(<ConvertRuleCard />);
    expect(container).toBeEmptyDOMElement();
  });

  it('is not offered while the workspace has the Sales module, where leads live, turned off', () => {
    state.org = { ...state.org!, salesEnabled: false };
    const { container } = render(<ConvertRuleCard />);
    expect(container).toBeEmptyDOMElement();
  });
});
