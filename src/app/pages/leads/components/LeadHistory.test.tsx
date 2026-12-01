// A lead's History card: who changed what, from what to what, and when, read from the audit
// trail. It replaced the status timeline, so it keeps that one's promises too: it reads the
// trail again when the lead moves on, and it reads the server's times as UTC.

import { beforeAll, beforeEach, describe, expect, it, onTestFinished, vi } from 'vitest';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { I18nProvider, loadCatalogue } from '@/app/i18n';
import type { AuditEvent } from '@/app/api/audit';

const audit = vi.fn();
vi.mock('@/app/api/audit', () => ({ getAuditLog: (...a: unknown[]) => audit(...a) }));
const { LeadHistory } = await import('./LeadHistory');

beforeAll(async () => {
  await loadCatalogue('fr');
});

beforeEach(() => {
  audit.mockReset();
});

const line = (id: string, over: Partial<AuditEvent>): AuditEvent => ({
  id, entityType: 'lead', entityId: 'l1', entityLabel: 'Inès Moreau', action: 'updated', summary: 'Updated phone',
  actorName: 'Pierre Dubois', createdAtUtc: '2026-11-30T09:00:00Z', ...over,
});

const LIFE: AuditEvent[] = [
  line('a4', {
    action: 'updated', summary: 'Updated email and phone', createdAtUtc: '2026-11-30T15:00:00Z',
    changes: [{ field: 'email', from: 'ines@example.ch', to: 'ines.moreau@example.ch' }, { field: 'phone', from: '+41 79 111 22 33', to: '+41 78 222 33 44' }],
  }),
  line('a3', { action: 'assigned', summary: 'Assigned to Sarah Martin', changes: [{ field: 'owner', from: 'Pierre Dubois', to: 'Sarah Martin' }], createdAtUtc: '2026-11-30T14:00:00Z' }),
  line('a2', { action: 'status_changed', summary: 'Status changed from New to Contacted', changes: [{ field: 'status', from: 'New', to: 'Contacted' }], createdAtUtc: '2026-11-30T13:00:00Z' }),
  line('a1', { action: 'created', summary: 'Lead created', actorName: 'System', createdAtUtc: '2026-11-30T12:00:00Z' }),
];

/** The text of the change that names this field, as one line reads. */
function changeText(field: string): string {
  return screen.getByText(field).closest('li')!.textContent!.replace(/\s+/g, ' ').trim();
}

describe('LeadHistory', () => {
  it('lists who changed what, from what to what, newest first', async () => {
    audit.mockResolvedValueOnce(LIFE);
    render(<LeadHistory leadId="l1" />);

    expect(await screen.findByText('Phone:')).toBeInTheDocument();
    expect(audit).toHaveBeenCalledWith({ entityType: 'lead', entityId: 'l1', limit: 9 });
    expect(changeText('Phone:')).toBe('Phone: +41 79 111 22 33 → +41 78 222 33 44');
    expect(changeText('Email:')).toBe('Email: ines@example.ch → ines.moreau@example.ch');
    expect(changeText('Owner:')).toBe('Owner: Pierre Dubois → Sarah Martin');
    expect(changeText('Status:')).toBe('Status: New → Contacted');

    const lines = screen.getByRole('list', { name: 'Changes to this lead, newest first' }).children;
    expect(lines).toHaveLength(4);
    expect(lines[0]!.textContent).toContain('ines.moreau@example.ch');
    expect(lines[3]!.textContent).toContain('Lead created');
    expect(lines[3]!.textContent).toContain('Automatic');
    expect(lines[0]!.textContent).toContain('Pierre Dubois');
  });

  it('reads again when the lead moves on, so a pipeline step shows without a reload', async () => {
    audit.mockResolvedValueOnce(LIFE.slice(2));
    const { rerender } = render(<LeadHistory leadId="l1" refreshKey="New|v1" />);
    expect(await screen.findByText('Lead created')).toBeInTheDocument();
    expect(screen.queryByText('Outreach:')).not.toBeInTheDocument();

    audit.mockResolvedValueOnce([
      line('a5', { changes: [{ field: 'pipeline.outreachStatus', from: null, to: 'attempted_no_answer' }], createdAtUtc: '2026-12-01T08:00:00Z' }),
      ...LIFE.slice(2),
    ]);
    rerender(<LeadHistory leadId="l1" refreshKey="Attempted Contact|v2" />);
    expect(await screen.findByText('Outreach:')).toBeInTheDocument();
    expect(changeText('Outreach:')).toBe('Outreach: —empty → Attempted contact — no answer');
    expect(audit).toHaveBeenCalledTimes(2);
  });

  it('says plainly when nothing was recorded yet', async () => {
    audit.mockResolvedValueOnce([]);
    render(<LeadHistory leadId="l1" />);
    expect(await screen.findByText('No changes recorded yet.')).toBeInTheDocument();
  });

  it('shows more on request, from the server, a page at a time', async () => {
    const many = Array.from({ length: 12 }, (_, i) => line(`m${i}`, {
      changes: [{ field: 'city', from: `Town ${i}`, to: `Town ${i + 1}` }],
      createdAtUtc: new Date(Date.UTC(2026, 10, 30, 12, 59 - i)).toISOString(),
    }));
    audit.mockResolvedValueOnce(many.slice(0, 9));
    render(<LeadHistory leadId="l1" />);
    expect(await screen.findAllByText('City:')).toHaveLength(8);

    audit.mockResolvedValueOnce(many);
    await userEvent.click(screen.getByRole('button', { name: 'Show more' }));
    await waitFor(() => expect(screen.getAllByText('City:')).toHaveLength(12));
    expect(audit).toHaveBeenLastCalledWith({ entityType: 'lead', entityId: 'l1', limit: 17 });
    expect(screen.queryByRole('button', { name: 'Show more' })).not.toBeInTheDocument();
  });

  it('words a pipeline step as the pipeline does, and names a field it does not know yet', async () => {
    audit.mockResolvedValueOnce([line('p1', {
      changes: [
        { field: 'pipeline.contractStatus', from: 'to_be_sent', to: 'yes' },
        { field: 'pipeline.meetingAttended', from: 'false', to: 'true' },
        { field: 'communicationLanguage', from: 'fr', to: 'en' },
      ],
    })]);
    render(<LeadHistory leadId="l1" />);
    expect(await screen.findByText('Contract:')).toBeInTheDocument();
    expect(changeText('Contract:')).toBe('Contract: To be sent → Yes');
    expect(changeText('Came to the meeting:')).toBe('Came to the meeting: No → Yes');
    expect(changeText('Communication language:')).toBe('Communication language: fr → en');
  });

  it('names the communication language and its languages, not their codes', async () => {
    audit.mockResolvedValueOnce([line('g1', { changes: [{ field: 'language', from: 'fr', to: 'en' }] })]);
    render(<LeadHistory leadId="l1" />);
    expect(await screen.findByText('Communication language:')).toBeInTheDocument();
    expect(changeText('Communication language:')).toBe('Communication language: Français → English');
  });

  it('says when it could not be read, and tries again', async () => {
    audit.mockRejectedValueOnce(new Error('offline'));
    render(<LeadHistory leadId="l1" />);
    expect(await screen.findByText('The history could not be loaded.')).toBeInTheDocument();
    audit.mockResolvedValueOnce(LIFE);
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText('Phone:')).toBeInTheDocument();
  });

  it('reads in French, with the no-break space French puts before a colon', async () => {
    audit.mockResolvedValueOnce(LIFE);
    render(<I18nProvider initialLanguage="fr"><LeadHistory leadId="l1" /></I18nProvider>);
    // The queries fold every space into a plain one; the text itself keeps the no-break one.
    expect((await screen.findByText('Téléphone :')).textContent).toBe('Téléphone\u00a0:');
    expect(changeText('Responsable :')).toBe('Responsable : Pierre Dubois → Sarah Martin');
    expect(screen.getByText('Lead créé')).toBeInTheDocument();
    expect(screen.getByRole('list', { name: 'Modifications de ce lead, de la plus récente à la plus ancienne' })).toBeInTheDocument();
  });

  it('reads the server time as UTC', async () => {
    // Pinned to Zurich: in a UTC test run, reading it as local time looks right.
    const tz = process.env.TZ;
    process.env.TZ = 'Europe/Zurich';
    onTestFinished(() => { process.env.TZ = tz; });
    audit.mockResolvedValueOnce([line('u1', { createdAtUtc: '2026-10-01T08:00:00' })]);
    const { container } = render(<LeadHistory leadId="l1" />);
    await waitFor(() => expect(container.querySelector('time')).not.toBeNull());
    expect(container.querySelector('time')!.getAttribute('dateTime')).toBe('2026-10-01T08:00:00.000Z');
    expect(container.querySelector('time')!.textContent).toMatch(/10:00/);
  });
});
