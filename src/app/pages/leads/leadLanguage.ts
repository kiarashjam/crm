// The language Cadence writes to a lead in: the one set on the lead, else the workspace's own,
// which is the language its welcome starts in (Settings › Welcome & portal), else French. The
// server reads it the same way (AppLanguages.ForLead), for the welcome, the members a lead
// becomes and the meeting invitation's "only people who read" filter.
//
// Not the workspace's locale: most workspaces still carry the de-CH they were created with,
// French clubs included, and every lead would read German overnight.

import { useEffect, useState } from 'react';
import { getOnboardingSettings } from '@/app/api/onboarding';
import { useOrgOptional } from '@/app/contexts/OrgContext';
import { asLanguage, type Language } from '@/app/i18n/languages';

/** The languages a lead can be written to in, French and English first: what clubs mostly offer. */
export const LEAD_LANGUAGES: readonly Language[] = ['fr', 'en', 'de'];

/** The workspace's language when it has not said one. */
export const FALLBACK_LEAD_LANGUAGE: Language = 'fr';

/** The language to write to this lead in. */
export function leadLanguage(lead: { language?: string | null } | null | undefined, workspaceDefault: Language): Language {
  return asLanguage(lead?.language) ?? workspaceDefault;
}

/** Whether the lead follows the workspace's language rather than one set on them. */
export function followsWorkspace(lead: { language?: string | null } | null | undefined): boolean {
  return asLanguage(lead?.language) === null;
}

// Read once per workspace and shared by every card and field that needs it: a list of fifty
// leads asks once, not fifty times, and switching workspace reads that one's.
const asked = new Map<string, Promise<Language>>();

function workspaceLanguage(workspaceId: string): Promise<Language> {
  let pending = asked.get(workspaceId);
  if (!pending) {
    pending = getOnboardingSettings()
      .then((s) => asLanguage(s?.defaultLanguage) ?? FALLBACK_LEAD_LANGUAGE)
      .catch(() => FALLBACK_LEAD_LANGUAGE);
    asked.set(workspaceId, pending);
  }
  return pending;
}

/** Forget the workspace's language, so the next reader asks again (after Welcome & portal is saved). */
export function forgetWorkspaceLeadLanguage(): void {
  asked.clear();
}

/** The workspace's language for leads; French until it has been read. */
export function useWorkspaceLeadLanguage(): Language {
  const workspaceId = useOrgOptional()?.currentOrgId ?? '';
  const [language, setLanguage] = useState<Language>(FALLBACK_LEAD_LANGUAGE);
  useEffect(() => {
    let live = true;
    void workspaceLanguage(workspaceId).then((l) => { if (live) setLanguage(l); });
    return () => { live = false; };
  }, [workspaceId]);
  return language;
}
