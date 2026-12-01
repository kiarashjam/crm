import { useT } from '@/app/i18n';
import { LANGUAGE_NAMES, asLanguage, type Language } from '@/app/i18n/languages';
import { cn } from '@/app/components/ui/utils';
import { LEAD_LANGUAGES } from '../leadLanguage';

/**
 * The language Cadence writes to a lead in, as a choice of the languages there are. It always
 * shows one: a lead with none set shows the workspace's, marked "(default)", so nobody reads a
 * blank and wonders. Each language is named in its own words, as the member form does.
 */
export function LeadLanguageSelect({
  id, value, workspaceDefault, onChange, disabled, className, describedBy,
}: {
  id: string;
  /** The language set on the lead; empty or none: the workspace's. */
  value?: string | null;
  workspaceDefault: Language;
  onChange: (language: Language) => void;
  disabled?: boolean;
  className?: string;
  describedBy?: string;
}) {
  const { t } = useT();
  const shown = asLanguage(value) ?? workspaceDefault;
  return (
    <select
      id={id}
      value={shown}
      disabled={disabled}
      aria-describedby={describedBy}
      onChange={(e) => {
        const next = asLanguage(e.target.value);
        if (next) onChange(next);
      }}
      className={cn(
        'h-9 w-full rounded-md border border-input bg-input-background px-3 text-sm disabled:cursor-not-allowed disabled:opacity-70',
        className,
      )}
    >
      {LEAD_LANGUAGES.map((code) => (
        <option key={code} value={code} lang={code}>
          {code === workspaceDefault ? t('leadLanguage.defaultOption', { language: LANGUAGE_NAMES[code] }) : LANGUAGE_NAMES[code]}
        </option>
      ))}
    </select>
  );
}
