// The welcome email's languages, as tabs over its editor: each says whether its email is
// written, so nobody has to open a tab to find out that a welcome in English cannot go yet.
// A language with no email is never sent another language's.

import { useRef, type KeyboardEvent } from 'react';
import { AlertTriangle, Check, LayoutTemplate } from 'lucide-react';
import type { OnboardingLanguage } from '@/app/api/onboarding';
import { cn } from '@/app/components/ui/utils';
import { useT } from '@/app/i18n';

/**
 * What a welcome in a language gets: its own email; none yet, while another language has one,
 * so a welcome in it cannot go until it is written; or, with none written in any language, the
 * portal's design.
 */
export type WelcomeLanguageState = 'written' | 'missing' | 'portal';

/** The state of each language, from which are written (as the server tells them apart: see welcomeEmailMissing). */
export function languageStates(
  languages: readonly OnboardingLanguage[], written: Record<OnboardingLanguage, boolean>,
): Record<OnboardingLanguage, WelcomeLanguageState> {
  const anyWritten = languages.some((l) => written[l]);
  const states = {} as Record<OnboardingLanguage, WelcomeLanguageState>;
  for (const l of languages) states[l] = written[l] ? 'written' : anyWritten ? 'missing' : 'portal';
  return states;
}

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
                state === 'written' ? 'text-emerald-700 dark:text-emerald-300' : state === 'missing' ? 'text-amber-700 dark:text-amber-300' : 'text-slate-500',
              )}
            >
              {state === 'written' ? <Check className="mt-px h-3.5 w-3.5 shrink-0" aria-hidden />
                : state === 'missing' ? <AlertTriangle className="mt-px h-3.5 w-3.5 shrink-0" aria-hidden />
                  : <LayoutTemplate className="mt-px h-3.5 w-3.5 shrink-0" aria-hidden />}
              <span>
                {state === 'written' ? t('welcome.written') : state === 'missing' ? t('welcome.noEmailYet') : t('welcome.portalDesign')}
              </span>
            </span>
          </button>
        );
      })}
    </div>
  );
}
