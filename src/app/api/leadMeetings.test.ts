// The lead's meetings and the two answers to a request: which calls they are, and that an
// answer never pretends to have been given where there is no server.
import { afterEach, describe, expect, it, vi } from 'vitest';

const client = vi.hoisted(() => ({ demo: false, fetch: vi.fn() }));
vi.mock('./apiClient', async (original) => ({
  ...(await original<typeof import('./apiClient')>()),
  servesDemoData: () => client.demo,
  authFetchJson: client.fetch,
}));

const { approveLeadMeeting, declineLeadMeeting, getLeadMeetings, MeetingsNeedServerError } = await import('./leadMeetings');
const { changesRecords, resourcesChangedBy } = await import('./dataChanged');

afterEach(() => {
  client.demo = false;
  client.fetch.mockReset();
});

describe("a lead's meetings", () => {
  it("reads the lead's meetings", async () => {
    client.fetch.mockResolvedValue([]);
    await getLeadMeetings('lead 1');
    expect(client.fetch).toHaveBeenCalledWith('/api/leads/lead%201/meetings', { signal: undefined });
  });

  it('posts the answer for the meeting', async () => {
    client.fetch.mockResolvedValue({ meeting: {}, emailed: true });
    await approveLeadMeeting('m1');
    expect(client.fetch).toHaveBeenLastCalledWith('/api/leads/meetings/m1/approve', { method: 'POST' });
    await declineLeadMeeting('m1');
    expect(client.fetch).toHaveBeenLastCalledWith('/api/leads/meetings/m1/decline', { method: 'POST' });
  });

  it('has no meetings in demo mode, and answers none there', async () => {
    client.demo = true;
    await expect(getLeadMeetings('l1')).resolves.toEqual([]);
    await expect(approveLeadMeeting('m1')).rejects.toBeInstanceOf(MeetingsNeedServerError);
    await expect(declineLeadMeeting('m1')).rejects.toBeInstanceOf(MeetingsNeedServerError);
    expect(client.fetch).not.toHaveBeenCalled();
  });

  it('an answer is a change to the leads: approving moves the stage, so lists read again', () => {
    expect(changesRecords('POST', '/api/leads/meetings/m1/approve')).toBe(true);
    expect(resourcesChangedBy('POST', '/api/leads/meetings/m1/approve')).toContain('leads');
    expect(resourcesChangedBy('POST', '/api/leads/meetings/m1/decline')).toContain('leads');
  });
});
