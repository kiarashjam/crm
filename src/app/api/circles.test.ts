// The circles as the browser reads them: from the server, asking for the circle by name (any
// name an option can have, slashes and ampersands included); and in demo mode, circles drawn from
// the demo club's own members and events, so every link on the page leads to a record that exists.

import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { http, HttpResponse } from 'msw';
import { server } from '@/test/mocks/server';
import { circleCondition, engagedShare, getCircle, getCircles } from './circles';

describe('circles from the server', () => {
  const BASE = 'http://api.test';
  let asked: string[];

  beforeEach(() => {
    vi.stubEnv('VITE_API_URL', BASE);
    localStorage.setItem('aci_user', JSON.stringify({ id: 'pat', name: 'Pierre', email: 'pierre@example.ch' }));
    localStorage.setItem('aci_token', 'token');
    localStorage.setItem('aci_org_id', 'org-a');
    asked = [];
    server.use(
      http.get(`${BASE}/api/circles`, ({ request }) => {
        asked.push(new URL(request.url).search);
        return HttpResponse.json({ fieldKey: 'interests', fieldLabel: 'Interests', fieldFound: true, currentMembers: 0, withoutInterest: 0, circles: [] });
      }),
      http.get(`${BASE}/api/circles/detail`, ({ request }) => {
        const url = new URL(request.url);
        asked.push(url.search);
        return HttpResponse.json({ name: url.searchParams.get('option'), members: [], events: [] });
      }),
    );
  });

  afterEach(() => {
    vi.unstubAllEnvs();
    localStorage.clear();
  });

  it('asks for the Interests field by default, and for another only when named', async () => {
    await getCircles();
    await getCircles('hobbies');
    expect(asked).toEqual(['', '?field=hobbies']);
  });

  it('asks for a circle by its name as the field writes it', async () => {
    expect((await getCircle('Tennis/padel & more')).name).toBe('Tennis/padel & more');
    expect(asked).toEqual(['?option=Tennis%2Fpadel%20%26%20more']);
  });
});

describe('circles in demo mode', () => {
  it('groups the demo club’s interests under families, largest circle first, with one member yet to record any', async () => {
    const data = await getCircles();
    expect(data.fieldFound).toBe(true);
    expect(data.withoutInterest).toBe(1);
    expect(data.circles[0]!.members).toBeGreaterThanOrEqual(data.circles[data.circles.length - 1]!.members);
    expect(new Set(data.circles.map((c) => c.family))).toEqual(new Set(['Sport & Wellness', 'Lifestyle', 'Culture & Travel', 'Business & Engagement']));
  });

  it('opens a circle with the demo club’s own members and events', async () => {
    const wine = await getCircle('wine');
    expect(wine.name).toBe('Wine');
    expect(wine.members.map((m) => m.id).every((id) => id.startsWith('mem-seed-'))).toBe(true);
    expect(wine.events.map((e) => e.eventId)).toEqual(['evt-seed-1']);
    await expect(getCircle('Polo')).rejects.toThrow(/no such circle/);
  });
});

describe('a circle’s figures', () => {
  it('writes the audience condition as the Members list does, and the engaged share in whole percent', () => {
    expect(circleCondition('interests', 'Fine dining')).toBe('interests:any:Fine dining');
    expect(engagedShare({ members: 3, engaged: 2 })).toBe(67);
    expect(engagedShare({ members: 0, engaged: 0 })).toBeNull();
  });
});
