const NAMED = 'workspace';
const ID = /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i;

/** A page, and the id of the workspace it is to open in: '' when the link's is no id at all. */
export interface WorkspaceLink { workspace: string; path: string }

/**
 * The workspace that a link names in `?workspace=`, and the page without it; null when it names none.
 *
 * Claude's links name it for somebody who belongs to several: a record opens only in its own
 * workspace, and the browser may be in another one. The app's own links stay in the tab's.
 */
export function workspaceOfLink(path: string): WorkspaceLink | null {
  const url = new URL(path, 'http://app');
  const id = url.searchParams.get(NAMED);
  if (id === null) return null;
  url.searchParams.delete(NAMED);
  return { workspace: ID.test(id) ? id.toLowerCase() : '', path: `${url.pathname}${url.search}${url.hash}` };
}
