// A page starts afresh when its tab switches workspace, and opens in the one that its link names.
import { useState } from 'react';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';

const LAKE = '0b8f7c1e-3d3f-4c3a-9b0e-2f6a7d1c5e90';
const HILL = '7a1d0c52-9a53-4a0f-8a53-6f7f3f0f8a11';
const org = vi.hoisted(() => ({
  currentOrgId: 'pavillon' as string | null, organizations: [] as { id: string }[], hasFetched: true, loading: false,
  setCurrentOrg: vi.fn(),
}));
vi.mock('@/app/contexts/OrgContext', () => ({ useOrgOptional: () => ({ ...org }) }));

import { WorkspaceOutlet } from './WorkspaceOutlet';

/** Every time the page was shown: in which workspace, and at which address. */
let shown: string[];

/** A page holding something of its own: a filter typed into it. */
function Page() {
  const [filter, setFilter] = useState('');
  const { pathname, search } = useLocation();
  shown.push(`${org.currentOrgId} ${pathname}${search}`);
  return <input aria-label="Filter" value={filter} onChange={(e) => setFilter(e.target.value)} />;
}

function app(link = '/leads') {
  return (
    <MemoryRouter initialEntries={[link]}>
      <Routes>
        <Route element={<WorkspaceOutlet />}>
          <Route path="/leads" element={<Page />} />
        </Route>
      </Routes>
    </MemoryRouter>
  );
}

beforeEach(() => {
  Object.assign(org, { currentOrgId: 'pavillon', organizations: [], hasFetched: true, loading: false });
  org.setCurrentOrg.mockReset();
  shown = [];
});

describe('a page when the workspace changes', () => {
  it('keeps what it holds while the workspace stays, and starts afresh in another', () => {
    const { rerender } = render(app());
    fireEvent.change(screen.getByLabelText('Filter'), { target: { value: 'assigned to Anna' } });

    rerender(app());
    expect(screen.getByLabelText('Filter')).toHaveValue('assigned to Anna');

    org.currentOrgId = 'lac-leman';
    rerender(app());
    expect(screen.getByLabelText('Filter')).toHaveValue('');
  });
});

describe('a link that names a workspace', () => {
  const link = `/leads?mine=true&workspace=${HILL}`;

  it('opens there, and shows nothing before the tab is there', () => {
    Object.assign(org, { currentOrgId: null, hasFetched: false });
    const { rerender } = render(app(link));
    expect(org.setCurrentOrg).not.toHaveBeenCalled();

    Object.assign(org, { currentOrgId: LAKE, organizations: [{ id: LAKE }, { id: HILL }], hasFetched: true });
    rerender(app(link));
    expect(org.setCurrentOrg.mock.calls).toEqual([[HILL]]);
    expect(shown).toEqual([]);

    org.currentOrgId = HILL;
    rerender(app(link));
    expect(shown).toEqual([`${HILL} /leads?mine=true`]);
  });

  it.each([['one they do not belong to', HILL], ['nothing', ''], ['no workspace', 'Hill Club']])('stays where the tab is when it names %s', (_, named) => {
    Object.assign(org, { currentOrgId: LAKE, organizations: [{ id: LAKE }] });
    render(app(`/leads?workspace=${named}`));
    expect(org.setCurrentOrg).not.toHaveBeenCalled();
    expect(shown).toEqual([`${LAKE} /leads`]);
  });
});
