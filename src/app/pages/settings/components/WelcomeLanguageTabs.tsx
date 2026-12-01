// The welcome email's languages, as tabs over its editor: each says whether its email is
// written, or which one members in that language get instead, so nobody has to open a
// tab to find out that English-speaking members are getting the French letter.

import { useRef, type KeyboardEvent } from 'react';
import { Check, CornerDownRight, LayoutTemplate } from 'lucide-react';
import type { OnboardingLanguage } from '@/app/api/onboarding';
import { cn } from '@/app/components/ui/utils';
import { useT, type MessageKey } from '@/app/i18n';

/** What members in a language get: its own email, the default language's, or the portal's design. */
export type WelcomeLanguageState = 'written' | 'fallback' | 'portal';

/** The state of each language, from which are written and the default language. */
export function languageStates(
  languages: readonly OnboardingLanguage[], written: Record<OnboardingLanguage, boolean>, defaultLanguage: OnboardingLanguage,
): Record<OnboardingLanguage, WelcomeLanguageState> {
  const states = {} as Record<OnboardingLanguage, WelcomeLanguageState>;
  for (const l of languages) states[l] = written[l] ? 'written' : l !== defaultLanguage && written[defaultLanguage] ? 'fallback' : 'portal';
  return states;
}

const USES: Record<OnboardingLanguage, MessageKey> = { fr: 'welcome.usesFr', en: 'welcome.usesEn' };

export function WelcomeLanguageTabs({
  languages, active, onSelect, states, defaultLanguage, panelId,
}: {
  languages: readonly { id: OnboardingLanguage; label: string }[];
  active: OnboardingLanguage;
  onSelect: (language: OnboardingLanguage) => void;
  states: Record<OnboardingLanguage, WelcomeLanguageState>;
  defaultLanguage: OnboardingLanguage;
  /** The editor the tabs switch, for screen readers. */
  panelId: string;
}) {
  const { t } = useT();
  const tabs = useRef<Record<string, HTMLButtonElement | null>>({});

  // Arrow keys move between the tabs, as tabs do.
  const onKeyDown = (e: KeyboardEvent<HTMLButtonElement>, index: number) => {
    const step = e.key === 'ArrowRight' ? 1 : e.key === 'ArrowLeft' ? -1 : 0;
    if (!step) return;
    e.preventDefault();
    const next = languages[(index + step + languages.length) % languages.length];
    if (!next) return;
    onSelect(next.id);
    tabs.current[next.id]?.focus();
  };

  return (
    <div role="tablist" aria-label={t('welcome.languages')} className="grid grid-cols-2 gap-1 rounded-xl border border-orange-100 bg-orange-50/60 p-1 dark:border-white/10 dark:bg-white/5">
      {languages.map((l, i) => {
        const state = states[l.id];
        const selected = active === l.id;
        const fallback = languages.find((x) => x.id === defaultLanguage);
        return (
          <button
            key={l.id}
            ref={(el) => { tabs.current[l.id] = el; }}
            type="button"
            role="tab"
            id={`welcome-language-${l.id}`}
            aria-selected={selected}
            aria-controls={panelId}
            tabIndex={selected ? 0 : -1}
            onClick={() => onSelect(l.id)}
            onKeyDown={(e) => onKeyDown(e, i)}
            className={cn(
              'flex min-w-0 flex-col items-start gap-1 rounded-lg px-3 py-2 text-left transition focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-orange-400',
              selected ? 'bg-white shadow-sm dark:bg-slate-800' : 'hover:bg-white/60 dark:hover:bg-white/5',
            )}
          >
            <span className="flex w-full min-w-0 flex-wrap items-center gap-x-2 gap-y-0.5">
              <span className={cn('text-sm font-semibold', selected ? 'text-slate-900 dark:text-white' : 'text-slate-600 dark:text-slate-300')}>{l.label}</span>
              {l.id === defaultLanguage && (
                <span className="shrink-0 rounded-full bg-slate-900/5 px-1.5 py-px text-[10px] font-medium uppercase tracking-wide text-slate-500 dark:bg-white/10 dark:text-slate-300">
                  {t('welcome.default')}
                </span>
              )}
            </span>
            <span
              className={cn(
                'inline-flex max-w-full items-start gap-1 text-xs',
                state === 'written' ? 'text-emerald-700 dark:text-emerald-300' : state === 'fallback' ? 'text-amber-700 dark:text-amber-300' : 'text-slate-500',
              )}
            >
              {state === 'written' ? <Check className="mt-px h-3.5 w-3.5 shrink-0" aria-hidden />
                : state === 'fallback' ? <CornerDownRight className="mt-px h-3.5 w-3.5 shrink-0" aria-hidden />
                  : <LayoutTemplate className="mt-px h-3.5 w-3.5 shrink-0" aria-hidden />}
              <span>
                {state === 'written' ? t('welcome.written') : state === 'fallback' && fallback ? t(USES[fallback.id]) : t('welcome.portalDesign')}
              </span>
            </span>
          </button>
        );
      })}
    </div>
  );
}
