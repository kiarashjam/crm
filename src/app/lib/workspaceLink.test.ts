import { describe, expect, it } from 'vitest';
import { workspaceOfLink } from './workspaceLink';

const LAKE = '0b8f7c1e-3d3f-4c3a-9b0e-2f6a7d1c5e90';

describe('workspaceOfLink', () => {
  it('is the workspace that a link names, and the page without it', () => {
    expect(workspaceOfLink(`/leads/abc-123?workspace=${LAKE}`)).toEqual({ workspace: LAKE, path: '/leads/abc-123' });
    expect(workspaceOfLink(`/deals?mine=true&workspace=${LAKE.toUpperCase()}&q=M%C3%BCller%20%26%20Co#top`))
      .toEqual({ workspace: LAKE, path: '/deals?mine=true&q=M%C3%BCller+%26+Co#top' });
  });

  it('is nothing for a link of the app itself, and no workspace for one that names something else', () => {
    expect(workspaceOfLink('/deals?mine=true')).toBeNull();
    expect(workspaceOfLink('/deals?mine=true&workspace=')).toEqual({ workspace: '', path: '/deals?mine=true' });
    expect(workspaceOfLink('/deals?workspace=//evil.example')).toEqual({ workspace: '', path: '/deals' });
  });
});
