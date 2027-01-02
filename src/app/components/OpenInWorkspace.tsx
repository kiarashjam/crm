import { useEffect } from 'react';
import { Navigate } from 'react-router-dom';
import type { useOrg } from '@/app/contexts/OrgContext';
import { PageLoader } from '@/app/components/PageLoader';
import type { WorkspaceLink } from '@/app/lib/workspaceLink';

/**
 * Opens a page in the workspace that its link names. Until the tab is there nothing of the page is
 * shown, so that it asks for nothing in the wrong workspace. Somebody who does not belong to that
 * one stays where they are, and the page says what it says of a record that is not there.
 */
export function OpenInWorkspace({ org, link }: { org: ReturnType<typeof useOrg>; link: WorkspaceLink }) {
  const { organizations, currentOrgId, setCurrentOrg, hasFetched, loading } = org;
  const known = hasFetched && !loading;
  const moves = known && currentOrgId !== link.workspace && organizations.some((o) => o.id === link.workspace);
  useEffect(() => {
    if (moves) setCurrentOrg(link.workspace);
  }, [moves, link.workspace, setCurrentOrg]);
  return !known || moves ? <PageLoader /> : <Navigate to={link.path} replace />;
}
