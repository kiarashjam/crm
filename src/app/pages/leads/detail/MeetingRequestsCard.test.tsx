// A lead's meeting requests, on the lead's page: what the person asked for on the website,
// approved or declined here. The website carries the answer out, so the card changes only
// once the server says the website took it, and says why when it did not.
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { ApiError } from '@/app/api/apiClient';
import type { LeadMeeting } from '@/app/api/leadMeetings';

const api = vi.hoisted(() => ({
  list: vi.fn(),
  approve: vi.fn(),
  decline: vi.fn(),
}));
vi.mock('@/app/api/leadMeetings', async (original) => ({
  ...(await original<typeof import('@/app/api/leadMeetings')>()),
  getLeadMeetings: api.list,
  approveLeadMeeting: api.approve,
  declineLeadMeeting: api.decline,
}));
const toast = vi.hoisted(() => ({ success: vi.fn(), warning: vi.fn(), error: vi.fn() }));
vi.mock('sonner', () => ({ toast }));

const { MeetingRequestsCard } = await import('./MeetingRequestsCard');

const DAY = 24 * 60 * 60 * 1000;
const iso = (ms: number) => new Date(ms).toISOString();

/** A request for a week from now, at a hotel, as the website reports it (Swiss winter time). */
function meeting(over: Partial<LeadMeeting> = {}): LeadMeeting {
  return {
    id: 'm1', leadId: 'l1', code: null,
    startsAtUtc: iso(Date.UTC(2099, 0, 15, 9, 30)), offsetMinutes: 60, durationMinutes: 45,
    meetingType: 'hotel', place: 'Beau-Rivage Palace, Lausanne', status: 'requested',
    createdAtUtc: iso(Date.now() - DAY), decidedAtUtc: null,
    ...over,
  };
}

const show = (props: Partial<React.ComponentProps<typeof MeetingRequestsCard>> = {}) =>
  render(<MeetingRequestsCard leadId="l1" leadName="Camille Durand" readOnly={false} {...props} />);

beforeEach(() => {
  api.list.mockReset();
  api.approve.mockReset();
  api.decline.mockReset();
  toast.success.mockReset();
  toast.warning.mockReset();
  toast.error.mockReset();
});

describe("a lead's meeting requests", () => {
  it('shows nothing for a lead who asked for no meeting', async () => {
    api.list.mockResolvedValue([]);
    const { container } = show();
    await waitFor(() => expect(api.list).toHaveBeenCalledWith('l1', expect.anything()));
    expect(container).toBeEmptyDOMElement();
  });

  it('shows the request with its time as the website gave it, how to meet and where', async () => {
    api.list.mockResolvedValue([meeting()]);
    show();
    const card = await screen.findByRole('region', { name: 'Meeting requests' });
    // 09:30 UTC at +01:00 is 10:30 on the website, whatever this browser's own zone.
    expect(within(card).getByText(/January.*2099, 10:30.* to 11:15/)).toBeInTheDocument();
    expect(within(card).getByText('At a hotel')).toBeInTheDocument();
    expect(within(card).getByText(/Beau-Rivage Palace, Lausanne/)).toBeInTheDocument();
    expect(within(card).getByText('1 to answer')).toBeInTheDocument();
    expect(within(card).getByText(/Camille Durand asked for this on the website/)).toBeInTheDocument();
    expect(within(card).getByRole('button', { name: /^Approve the meeting on / })).toBeEnabled();
    expect(within(card).getByRole('button', { name: /^Decline the meeting on / })).toBeEnabled();
  });

  it('asks once more before approving, then says the person was emailed and tells the page', async () => {
    api.list.mockResolvedValue([meeting()]);
    api.approve.mockResolvedValue({ meeting: meeting({ status: 'booked', decidedAtUtc: iso(Date.now()) }), emailed: true });
    const onChanged = vi.fn();
    const user = userEvent.setup();
    show({ onChanged });

    await user.click(await screen.findByRole('button', { name: /^Approve the meeting on / }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Approve this meeting?' });
    expect(within(dialog).getByText(/Camille Durand will be emailed that the meeting on .* is confirmed\./)).toBeInTheDocument();
    expect(api.approve).not.toHaveBeenCalled();

    await user.click(within(dialog).getByRole('button', { name: 'Approve and email' }));
    await waitFor(() => expect(api.approve).toHaveBeenCalledWith('m1'));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());

    expect(toast.success).toHaveBeenCalledWith('Meeting confirmed. Camille Durand has been emailed.');
    expect(onChanged).toHaveBeenCalledTimes(1);
    const card = screen.getByRole('region', { name: 'Meeting requests' });
    expect(within(card).getByText('Confirmed')).toBeInTheDocument();
    expect(within(card).queryByRole('button', { name: /^Approve/ })).not.toBeInTheDocument();
    expect(within(card).queryByText('1 to answer')).not.toBeInTheDocument();
  });

  it('"Not yet" answers nothing', async () => {
    api.list.mockResolvedValue([meeting()]);
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: /^Decline the meeting on / }));
    const dialog = await screen.findByRole('alertdialog', { name: 'Decline this request?' });
    await user.click(within(dialog).getByRole('button', { name: 'Not yet' }));
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument());
    expect(api.decline).not.toHaveBeenCalled();
    expect(screen.getByText('To answer')).toBeInTheDocument();
  });

  it('declines, and says so when the website could not email the person', async () => {
    api.list.mockResolvedValue([meeting()]);
    api.decline.mockResolvedValue({ meeting: meeting({ status: 'declined', decidedAtUtc: iso(Date.now()) }), emailed: false });
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: /^Decline the meeting on / }));
    await user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Decline and email' }));
    await waitFor(() => expect(api.decline).toHaveBeenCalledWith('m1'));
    await waitFor(() => expect(toast.warning).toHaveBeenCalledWith(
      'Request declined, but the website could not email Camille Durand. Let them know yourself.'));
    expect(toast.success).not.toHaveBeenCalled();
    expect(screen.getByText('Declined')).toBeInTheDocument();
  });

  it('changes nothing and says why when the website could not be reached', async () => {
    api.list.mockResolvedValue([meeting()]);
    api.approve.mockRejectedValue(new ApiError('The website could not be reached.', 502, '/api/leads/meetings/m1/approve', true, 'Meeting.SendFailed'));
    const onChanged = vi.fn();
    const user = userEvent.setup();
    show({ onChanged });
    await user.click(await screen.findByRole('button', { name: /^Approve the meeting on / }));
    await user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Approve and email' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('The website could not be reached, so nothing was changed and nobody was emailed.');
    expect(screen.getByText('To answer')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /^Approve the meeting on / })).toBeEnabled();
    expect(onChanged).not.toHaveBeenCalled();
    expect(toast.success).not.toHaveBeenCalled();
  });

  it('reads the list again when the request was answered meanwhile', async () => {
    api.list.mockResolvedValueOnce([meeting()]).mockResolvedValueOnce([meeting({ status: 'declined' })]);
    api.approve.mockRejectedValue(new ApiError('Already answered.', 409, '/api/leads/meetings/m1/approve', true, 'Meeting.AlreadyProcessed'));
    const user = userEvent.setup();
    show();
    await user.click(await screen.findByRole('button', { name: /^Approve the meeting on / }));
    await user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Approve and email' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('This request has already been answered.');
    await waitFor(() => expect(api.list).toHaveBeenCalledTimes(2));
    expect(await screen.findByText('Declined')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Approve the meeting on / })).not.toBeInTheDocument();
  });

  it('offers no answer to someone who may only read', async () => {
    api.list.mockResolvedValue([meeting()]);
    show({ readOnly: true });
    expect(await screen.findByText('Someone who may edit records can approve or decline it.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Approve/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Decline/ })).not.toBeInTheDocument();
  });

  it('offers no answer to a request whose time went by, and lists the ones to answer first', async () => {
    api.list.mockResolvedValue([
      meeting({ id: 'old', startsAtUtc: iso(Date.UTC(2020, 5, 2, 8, 0)), offsetMinutes: 120, meetingType: 'video', place: null }),
      meeting({ id: 'done', startsAtUtc: iso(Date.UTC(2021, 5, 2, 8, 0)), status: 'booked', meetingType: 'address', place: 'Rue de Bourg 12' }),
      meeting({ id: 'm1', code: 'RDV-4821' }),
    ]);
    show();
    const items = await screen.findAllByRole('listitem');
    expect(items).toHaveLength(3);
    const rows = items as [HTMLElement, HTMLElement, HTMLElement];
    expect(within(rows[0]).getByText('To answer')).toBeInTheDocument();
    expect(within(rows[0]).getByText('Code RDV-4821')).toBeInTheDocument();
    expect(within(rows[1]).getByText('Confirmed')).toBeInTheDocument();
    expect(within(rows[1]).getByText('At an address they chose')).toBeInTheDocument();
    expect(within(rows[2]).getByText('Never answered')).toBeInTheDocument();
    expect(within(rows[2]).getByText('Its time went by without an answer.')).toBeInTheDocument();
    expect(within(rows[2]).queryByRole('button')).not.toBeInTheDocument();
    expect(screen.getAllByRole('button', { name: /^(Approve|Decline) the meeting on / })).toHaveLength(2);
  });
});
