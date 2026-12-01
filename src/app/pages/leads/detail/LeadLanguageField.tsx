import { useState } from 'react';
import { Languages } from 'lucide-react';
import { toast } from 'sonner';
import { useT } from '@/app/i18n';
import type { Language } from '@/app/i18n/languages';
import { LeadLanguageSelect } from '../components/LeadLanguageSelect';
import { followsWorkspace, useWorkspaceLeadLanguage } from '../leadLanguage';

/**
 * The lead's communication language, beside their name, email and phone. Changing it saves at
 * once, as the fields above it do. Someone who may only read sees it, and cannot change it.
 */
export function LeadLanguageField({ lead, readOnly, save }: {
  lead: { id: string; language?: string | null };
  readOnly?: boolean;
  /** Saves the change; true once it is saved. */
  save: (language: Language) => Promise<boolean>;
}) {
  const { t } = useT();
  const workspaceDefault = useWorkspaceLeadLanguage();
  const [saving, setSaving] = useState(false);
  const id = `lead-language-${lead.id}`;

  const choose = async (next: Language) => {
    setSaving(true);
    try {
      if (await save(next)) toast.success(t('leadLanguage.saved'));
    } catch {
      toast.error(t('leadLanguage.notSaved'));
    } finally {
      setSaving(false);
    }
  };

  return (
    <div>
      <label htmlFor={id} className="mb-1 flex items-center gap-1.5 text-[11px] font-semibold uppercase tracking-wider text-slate-500">
        <Languages className="h-3.5 w-3.5 text-slate-500" aria-hidden />
        {t('leadLanguage.label')}
      </label>
      <LeadLanguageSelect
        id={id}
        value={lead.language}
        workspaceDefault={workspaceDefault}
        onChange={(next) => void choose(next)}
        disabled={readOnly || saving}
        describedBy={`${id}-hint`}
      />
      <p id={`${id}-hint`} className="mt-1 text-xs text-slate-500">
        {followsWorkspace(lead) ? t('leadLanguage.followsWorkspace') : t('leadLanguage.hint')}
      </p>
    </div>
  );
}
