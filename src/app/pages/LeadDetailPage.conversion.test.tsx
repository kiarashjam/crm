// Converting a lead, and taking it back. A lead converted too early could not be made a
// lead again, its page did not say where the welcome letter is sent from, and its phases
// were locked, so a signature or a deposit that came afterwards could not be recorded.
// A workspace can also ask that a lead be signed and paid before it is converted: the
// page then says what is missing, and asks "convert now?" once the deposit is in.
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import { ApiError } from '@/app/api/apiClient';
import type { Lead } from '@/app/api/types';
import { withQueries } from '@/test/queryWrapper';

const api = vi.hoisted(() => ({
  getLeadById: vi.fn(), updateLead: vi.fn(), unconvertLead: vi.fn(), getCompanies: vi.fn(), getContacts: vi.fn(),
  getLeadStatuses: vi.fn(), getLeadSources: vi.fn(), getActivitiesByLead: vi.fn(), getTasksByLead: vi.fn(),
  createActivity: vi.fn(),
}));
vi.mock('@/app/api', async () => ({ ...(await vi.importActual<typeof import('@/app/api')>('@/app/api')), ...api }));
// The tracker saves a phase through these two modules directly.
vi.mock('@/app/api/leads', async () => ({
  ...(await vi.importActual<typeof import('@/app/api/leads')>('@/app/api/leads')),
  updateLead: api.updateLead,
}));
vi.mock('@/app/api/activities', async () => ({
  ...(await vi.importActual<typeof import('@/app/api/activities')>('@/app/api/activities')),
  createActivity: api.createActivity,
}));
vi.mock('@/app/api/organizations', async () => ({
  ...(await vi.importActual<typeof import('@/app/api/organizations')>('@/app/api/organizations')),
  getOrgMembers: async () => [],
}));
vi.mock('@/app/components/AppHeader', () => ({ default: () => null }));
vi.mock('@/app/hooks/useMotionPreference', () => ({ useMotionPreference: () => true }));

const org = vi.hoisted(() => ({
  id: 'org-1', name: 'Pavillon 46', ownerUserId: 'u', isOwner: true, role: 0, currency: 'CHF', locale: 'de-CH',
  timeZone: 'Europe/Zurich', convertNeedsDeposit: false as boolean | undefined,
}));
const view = vi.hoisted(() => ({ readOnly: false }));
vi.mock('@/app/contexts/OrgContext', () => ({
  useOrg: () => ({ isReadOnly: view.readOnly, currentOrg: org, currentOrgId: org.id, organizations: [org] }),
  useOrgOptional: () => ({ currentOrg: org }),
}));

const toast = vi.hoisted(() => ({ success: vi.fn(), error: vi.fn(), info: vi.fn(), message: vi.fn() }));
vi.mock('sonner', () => ({ toast }));

const LeadDetailPage = (await import('./LeadDetailPage')).default;

const base: Lead = { id: 'l1', name: 'Jean Dupont', email: 'jean@example.ch', status: 'Qualified', version: 'v1' };
const converted: Lead = { ...base, isConverted: true, convertedToDealId: 'd1', convertedToContactId: 'c1' };
/** The same lead once it is open again, as the server answers it: the contact it became stays on it. */
const reopened: Lead = { ...base, isConverted: false, convertedToDealId: undefined, convertedToContactId: 'c1', version: 'v2' };

/** Everything recorded but the day the deposit came in. */
const UNPAID = {
  outreachStatus: 'contacted', contactOutcome: 'meeting_scheduled', meetingDate: '2026-11-20',
  meetingAttended: true, stillInterested: true,
  contractStatus: 'yes', contractSentDate: '2026-11-25',
  contractSigned: 'yes', signatureDate: '2026-12-01',
  depositStatus: 'paid',
};
const HINT = 'To convert this lead, record the signature and the deposit, each with its date.';

beforeEach(() => {
  for (const fn of Object.values(api)) fn.mockReset();
  for (const fn of Object.values(toast)) fn.mockReset();
  org.convertNeedsDeposit = false;
  view.readOnly = false;
  api.getCompanies.mockResolvedValue([]);
  api.getContacts.mockResolvedValue([]);
  api.getLeadStatuses.mockResolvedValue([]);
  api.getLeadSources.mockResolvedValue([]);
  api.getActivitiesByLead.mockResolvedValue([]);
  api.getTasksByLead.mockResolvedValue([]);
  api.createActivity.mockResolvedValue(null);
});

/** Shows where the page went, so a test can see a hand-over to the list. */
function Where() {
  const { pathname, search } = useLocation();
  return <p data-testid="where">{pathname}{search}</p>;
}

function renderPage() {
  render(withQueries(
    <MemoryRouter initialEntries={['/leads/l1']}>
      <Routes>
        <Route path="/leads/:id" element={<LeadDetailPage />} />
        <Route path="/leads" element={<Where />} />
      </Routes>
    </MemoryRouter>,
  ));
}

const convertButton = () => screen.findByRole('button', { name: /^convert$/i }, { timeout: 5000 });

describe('undoing a conversion', () => {
  it('makes it an open lead again, after saying that nothing is deleted', { timeout: 15000 }, async () => {
    api.getLeadById.mockResolvedValue(converted);
    api.unconvertLead.mockResolvedValue(reopened);
    renderPage();

    expect(await screen.findByText('This lead is converted. The welcome letter is sent from its deal.', undefined, { timeout: 5000 })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Go to the deal' })).toHaveAttribute('href', '/deals/d1');

    fireEvent.click(screen.getByRole('button', { name: 'Undo conversion' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Undo this conversion?' });
    expect(dialog).toHaveTextContent('Jean Dupont becomes an open lead again.');
    expect(dialog).toHaveTextContent('Nothing is deleted: the contact and the deal stay.');
    expect(api.unconvertLead).not.toHaveBeenCalled();

    fireEvent.click(within(dialog).getByRole('button', { name: 'Undo conversion' }));

    await waitFor(() => expect(api.unconvertLead).toHaveBeenCalledWith('l1'));
    await waitFor(() => expect(toast.success).toHaveBeenCalledWith('Conversion undone. Jean Dupont is an open lead again.'));
    // An open lead again: Convert is back, the strip and its way to the deal are gone.
    expect(await convertButton()).toBeEnabled();
    expect(screen.queryByRole('button', { name: 'Undo conversion' })).not.toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Go to the deal' })).not.toBeInTheDocument();
  });

  it('keeps it converted when the person thinks again', async () => {
    api.getLeadById.mockResolvedValue(converted);
    renderPage();

    fireEvent.click(await screen.findByRole('button', { name: 'Undo conversion' }, { timeout: 5000 }));
    fireEvent.click(await screen.findByRole('button', { name: 'Keep it converted' }));

    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    expect(api.unconvertLead).not.toHaveBeenCalled();
    expect(screen.getByRole('button', { name: 'Undo conversion' })).toBeInTheDocument();
  });

  it('says why a lead converted without a deal has no welcome letter, and what stays', async () => {
    api.getLeadById.mockResolvedValue({ ...converted, convertedToDealId: undefined });
    renderPage();

    expect(await screen.findByText(/converted to a contact, without a deal/i, undefined, { timeout: 5000 })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Go to the deal' })).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Undo conversion' }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Undo this conversion?' });
    expect(dialog).toHaveTextContent('Nothing is deleted: the contact stays.');
    expect(dialog).not.toHaveTextContent(/the deal/i);
  });

  it('says so in our words when the server refuses, and changes nothing', async () => {
    api.getLeadById.mockResolvedValue(converted);
    api.unconvertLead.mockRejectedValue(new ApiError('Boom', 500, '/api/leads/l1/unconvert', true));
    const quiet = vi.spyOn(console, 'error').mockImplementation(() => {});
    renderPage();

    fireEvent.click(await screen.findByRole('button', { name: 'Undo conversion' }, { timeout: 5000 }));
    const dialog = await screen.findByRole('alertdialog');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Undo conversion' }));

    await waitFor(() => expect(toast.error).toHaveBeenCalledWith('The conversion could not be undone. Nothing was changed.'));
    expect(toast.success).not.toHaveBeenCalled();
    expect(await screen.findByRole('button', { name: 'Undo conversion' })).toBeInTheDocument();
    quiet.mockRestore();
  });

  it('shows the lead as it stands when someone else undid it first', { timeout: 15000 }, async () => {
    api.getLeadById.mockResolvedValueOnce(converted).mockResolvedValue(reopened);
    api.unconvertLead.mockRejectedValue(new ApiError('This lead is not converted.', 409, '/api/leads/l1/unconvert', true, 'Lead.NotConverted'));
    renderPage();

    fireEvent.click(await screen.findByRole('button', { name: 'Undo conversion' }, { timeout: 5000 }));
    const dialog = await screen.findByRole('alertdialog');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Undo conversion' }));

    await waitFor(() => expect(toast.info).toHaveBeenCalledWith('This lead was no longer converted. Here it is as it stands now.'));
    expect(toast.error).not.toHaveBeenCalled();
    expect(await convertButton()).toBeInTheDocument();
  });

  it('is not offered to someone who can only look', async () => {
    view.readOnly = true;
    api.getLeadById.mockResolvedValue(converted);
    renderPage();

    expect(await screen.findByText('This lead is converted. The welcome letter is sent from its deal.', undefined, { timeout: 5000 })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Undo conversion' })).not.toBeInTheDocument();
  });
});

describe("a converted lead's phases", () => {
  it('can still be filled in, for a deposit that came afterwards', async () => {
    const lead = { ...converted, pipelineState: JSON.stringify(UNPAID) };
    api.getLeadById.mockResolvedValue(lead);
    api.updateLead.mockResolvedValue({ ...lead, pipelineState: JSON.stringify({ ...UNPAID, paymentDate: '2026-12-10' }), version: 'v2' });
    renderPage();

    const paid = await screen.findByLabelText('Payment date', undefined, { timeout: 5000 });
    expect(paid).toBeEnabled();
    fireEvent.change(paid, { target: { value: '2026-12-10' } });

    // Only the pipeline is sent: the server accepts nothing else on a converted lead.
    await waitFor(() => expect(api.updateLead).toHaveBeenCalled());
    const [id, sent] = api.updateLead.mock.calls[0] as [string, Record<string, unknown>];
    expect(id).toBe('l1');
    expect(Object.keys(sent)).toEqual(['pipelineState']);
    expect(JSON.parse(sent.pipelineState as string)).toMatchObject({ paymentDate: '2026-12-10' });
    // The save is through once the timeline is read again. It is converted already, so
    // there is nothing to ask.
    await waitFor(() => expect(api.getActivitiesByLead).toHaveBeenCalledTimes(2));
    expect(toast.error).not.toHaveBeenCalled();
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
  });
});

describe('a workspace that converts only signed and paid leads', () => {
  beforeEach(() => { org.convertNeedsDeposit = true; });

  it('greys Convert out and says what is missing', async () => {
    api.getLeadById.mockResolvedValue(base);
    renderPage();

    expect(await convertButton()).toBeDisabled();
    expect(screen.getByText(HINT)).toBeInTheDocument();
    expect(await convertButton()).toHaveAccessibleDescription(HINT);
  });

  it('leaves Convert alone once the signature and the deposit are recorded', async () => {
    api.getLeadById.mockResolvedValue({ ...base, pipelineState: JSON.stringify({ ...UNPAID, paymentDate: '2026-12-10' }) });
    renderPage();

    expect(await convertButton()).toBeEnabled();
    expect(screen.queryByText(HINT)).not.toBeInTheDocument();
  });

  it('asks "convert now?" once the deposit is recorded, and hands over to the conversion', async () => {
    const lead = { ...base, pipelineState: JSON.stringify(UNPAID) };
    api.getLeadById.mockResolvedValue(lead);
    api.updateLead.mockResolvedValue({ ...lead, pipelineState: JSON.stringify({ ...UNPAID, paymentDate: '2026-12-10' }), version: 'v2' });
    renderPage();

    expect(await convertButton()).toBeDisabled();
    fireEvent.change(screen.getByLabelText('Payment date'), { target: { value: '2026-12-10' } });

    const dialog = await screen.findByRole('alertdialog', { name: 'Convert this lead now?' });
    expect(dialog).toHaveTextContent('The signature and the deposit of Jean Dupont are recorded.');

    fireEvent.click(within(dialog).getByRole('button', { name: 'Convert now' }));
    expect(await screen.findByTestId('where')).toHaveTextContent('/leads?convertLeadId=l1');
  });

  it('asks nothing when the save was refused', async () => {
    api.getLeadById.mockResolvedValue({ ...base, pipelineState: JSON.stringify(UNPAID) });
    api.updateLead.mockRejectedValue(new Error('offline'));
    renderPage();

    fireEvent.change(await screen.findByLabelText('Payment date', undefined, { timeout: 5000 }), { target: { value: '2026-12-10' } });

    await waitFor(() => expect(toast.error).toHaveBeenCalled());
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
    expect(await convertButton()).toBeDisabled();
  });
});

describe('a workspace that converts at any time', () => {
  it('still asks "convert now?" when the deposit is recorded, and "Not now" leaves the lead open', async () => {
    const lead = { ...base, pipelineState: JSON.stringify(UNPAID) };
    api.getLeadById.mockResolvedValue(lead);
    api.updateLead.mockResolvedValue({ ...lead, pipelineState: JSON.stringify({ ...UNPAID, paymentDate: '2026-12-10' }), version: 'v2' });
    renderPage();

    expect(await convertButton()).toBeEnabled();
    fireEvent.change(screen.getByLabelText('Payment date'), { target: { value: '2026-12-10' } });

    const dialog = await screen.findByRole('alertdialog', { name: 'Convert this lead now?' });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Not now' }));

    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    expect(await convertButton()).toBeEnabled();
    expect(screen.queryByTestId('where')).not.toBeInTheDocument();
  });
});
