// A workspace can ask that a lead be signed and paid before it is converted. The list
// says so before a dialog is filled in for nothing, and says it in our words when the
// server is the one that refuses. And an empty search is "nothing matches": the list
// opens on Active, which hides converted leads, so a search for a customer converted a
// minute ago was answered with "Add your first lead".
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { withQueries } from '@/test/queryWrapper';
import { ApiError } from '@/app/api/apiClient';
import type { Lead } from '@/app/api/types';

const NOT_READY = 'This lead cannot be converted yet. Record the signature and the deposit first, each with its date.';
const SIGNED_AND_PAID = JSON.stringify({
  contractSigned: 'yes', signatureDate: '2026-12-01', depositStatus: 'paid', paymentDate: '2026-12-03',
});

const lead: Lead = { id: 'l1', name: 'Jean Dupont', email: 'jean@example.ch', status: 'Qualified' };

const api = vi.hoisted(() => ({
  getLeads: vi.fn(), getLeadsPaged: vi.fn(), getLeadStats: vi.fn(), getLeadById: vi.fn(),
  getCompanies: vi.fn(), getContacts: vi.fn(), getDeals: vi.fn(), getPipelines: vi.fn(),
  getLeadStatuses: vi.fn(), getLeadSources: vi.fn(), getActivitiesByLeadIds: vi.fn(), convertLead: vi.fn(),
}));
vi.mock('@/app/api', async () => ({ ...(await vi.importActual<typeof import('@/app/api')>('@/app/api')), ...api }));
vi.mock('@/app/api/organizations', async () => ({
  ...(await vi.importActual<typeof import('@/app/api/organizations')>('@/app/api/organizations')),
  getOrgMembers: async () => [],
}));
vi.mock('@/app/components/AppHeader', () => ({ default: () => null }));
vi.mock('@/app/components/duplicates', () => ({ DuplicateMerge: () => null, LEAD_DUPLICATES: {} }));

const org = vi.hoisted(() => ({
  id: 'org-1', name: 'Pavillon 46', ownerUserId: 'u', isOwner: true, role: 0, currency: 'CHF', locale: 'de-CH',
  timeZone: 'Europe/Zurich', convertNeedsDeposit: false as boolean | undefined,
}));
vi.mock('@/app/contexts/OrgContext', () => ({
  useOrg: () => ({ isReadOnly: false, currentOrg: org, currentOrgId: org.id, organizations: [org] }),
  useOrgOptional: () => ({ currentOrg: org }),
}));

const toast = vi.hoisted(() => ({ success: vi.fn(), error: vi.fn(), info: vi.fn(), message: vi.fn() }));
vi.mock('sonner', () => ({ toast }));

const Leads = (await import('./Leads')).default;

function serve(theLead: Lead) {
  api.getLeads.mockResolvedValue([theLead]);
  api.getLeadsPaged.mockResolvedValue({ items: [theLead], totalCount: 1, page: 1, pageSize: 25 });
  api.getLeadById.mockResolvedValue(theLead);
}

beforeEach(() => {
  for (const fn of Object.values(api)) fn.mockReset();
  for (const fn of Object.values(toast)) fn.mockReset();
  localStorage.clear();
  sessionStorage.clear();
  org.convertNeedsDeposit = false;
  serve(lead);
  api.getLeadStats.mockResolvedValue(null);
  api.getCompanies.mockResolvedValue([]);
  api.getContacts.mockResolvedValue([]);
  api.getDeals.mockResolvedValue([]);
  api.getPipelines.mockResolvedValue([]);
  api.getLeadStatuses.mockResolvedValue([]);
  api.getLeadSources.mockResolvedValue([]);
  api.getActivitiesByLeadIds.mockResolvedValue([]);
});

// The lead page hands over with ?convertLeadId=, which opens the dialog for that lead.
function renderList(at = '/leads?convertLeadId=l1') {
  render(withQueries(
    <MemoryRouter initialEntries={[at]}>
      <Leads />
    </MemoryRouter>,
  ));
}

describe('a workspace that converts only signed and paid leads', () => {
  it('opens no dialog for a lead that is not there yet, and says what is missing', async () => {
    org.convertNeedsDeposit = true;
    renderList();

    await waitFor(() => expect(toast.error).toHaveBeenCalled(), { timeout: 5000 });
    expect(toast.error.mock.calls[0]?.[0]).toBe(NOT_READY);
    expect(toast.error.mock.calls[0]?.[1]).toMatchObject({ action: { label: 'Open the lead' } });
    expect(screen.queryByRole('button', { name: /create new deal/i })).not.toBeInTheDocument();
    expect(api.convertLead).not.toHaveBeenCalled();
  });

  it('opens the dialog once the signature and the deposit are recorded', async () => {
    org.convertNeedsDeposit = true;
    serve({ ...lead, pipelineState: SIGNED_AND_PAID });
    renderList();

    expect(await screen.findByRole('button', { name: /create new deal/i }, { timeout: 5000 })).toBeInTheDocument();
    expect(toast.error).not.toHaveBeenCalled();
  });

  it('asks nothing of a workspace that has not switched the rule on', async () => {
    renderList();

    expect(await screen.findByRole('button', { name: /create new deal/i }, { timeout: 5000 })).toBeInTheDocument();
    expect(toast.error).not.toHaveBeenCalled();
  });

  it("says it in our words when the server refuses, and closes the dialog", async () => {
    // The rule was switched on while the dialog was open: this browser still thinks it is off.
    api.convertLead.mockRejectedValue(new ApiError(
      'A lead is converted once its signature and its deposit are recorded.', 409, '/api/leads/l1/convert', true, 'Lead.NotReadyToConvert',
    ));
    renderList();
    fireEvent.click(await screen.findByRole('button', { name: /create new deal/i }, { timeout: 5000 }));
    fireEvent.click(screen.getByRole('button', { name: /convert lead/i }));

    await waitFor(() => expect(toast.error).toHaveBeenCalledWith(NOT_READY));
    await waitFor(() => expect(screen.queryByRole('button', { name: /convert lead/i })).not.toBeInTheDocument());
  });
});

describe('an empty list', () => {
  const none = { items: [], totalCount: 0, page: 1, pageSize: 25 };
  const counts = (converted: number) => ({
    total: converted, converted, active: 0, newLeads: 0, contacted: 0, qualified: 0,
    conversionRate: converted > 0 ? 100 : 0, thisWeek: 0, hotLeads: 0,
  });

  beforeEach(() => {
    api.getLeads.mockResolvedValue([]);
    api.getLeadsPaged.mockResolvedValue(none);
  });

  it('that hides converted leads says nothing matches, and offers to search them too', async () => {
    api.getLeadStats.mockResolvedValue(counts(3));
    renderList('/leads');

    expect(await screen.findByText('No leads match your search or filters.', undefined, { timeout: 5000 })).toBeInTheDocument();
    expect(screen.getByText(/converted leads are not shown under/i)).toBeInTheDocument();
    expect(screen.queryByText(/start building your pipeline/i)).not.toBeInTheDocument();

    api.getLeadsPaged.mockClear();
    fireEvent.click(screen.getByRole('button', { name: 'Search converted leads too' }));

    // The list is read again, converted leads included.
    await waitFor(() => expect(api.getLeadsPaged).toHaveBeenCalled());
    const calls = api.getLeadsPaged.mock.calls;
    const asked = calls[calls.length - 1]?.[0] as { converted?: string } | undefined;
    expect(asked?.converted).toBe('all');
  });

  it('of a workspace with no leads at all still invites to add the first one', async () => {
    api.getLeadStats.mockResolvedValue(counts(0));
    renderList('/leads');

    expect(await screen.findByText(/start building your pipeline/i, undefined, { timeout: 5000 })).toBeInTheDocument();
    expect(screen.queryByText('No leads match your search or filters.')).not.toBeInTheDocument();
  });
});
