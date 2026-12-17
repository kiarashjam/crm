import { useEffect, useState } from 'react';
import { ArrowRightCircle, GitMerge, Loader2, Mail, Pencil, Plus, RefreshCw, Trash2, Undo2, UserPlus } from 'lucide-react';
import { getAuditLog, type AuditAction, type AuditChange, type AuditEvent } from '@/app/api/audit';
import { RetryButton } from '@/app/components/LoadFailed';
import { cn } from '@/app/components/ui/utils';
import { useFormat, useT, type Formats, type I18nValue, type MessageKey } from '@/app/i18n';
import { LANGUAGE_NAMES, type Language } from '@/app/i18n/languages';
import { establishmentTypeOption } from '@/app/lib/leadKinds';
import {
  CONTRACT_LABELS, DEPOSIT_LABELS, DROPOUT_REASON_LABELS, OUTCOME_LABELS, OUTREACH_LABELS,
  REJECTION_REASON_LABELS, SIGNED_LABELS,
} from '../leadPipeline';

/** Lines shown at first, and added by each "Show more". */
const PAGE = 8;
/** The most the audit API returns at once. */
const MAX = 500;

type T = I18nValue['t'];

interface ActionIcon { icon: React.ElementType; tone: string }

const EDITED: ActionIcon = { icon: Pencil, tone: 'bg-blue-100 text-blue-600' };

const ACTION_ICON: Partial<Record<AuditAction, ActionIcon>> = {
  created: { icon: Plus, tone: 'bg-emerald-100 text-emerald-700' },
  updated: EDITED,
  deleted: { icon: Trash2, tone: 'bg-red-100 text-red-600' },
  status_changed: { icon: RefreshCw, tone: 'bg-amber-100 text-amber-700' },
  assigned: { icon: UserPlus, tone: 'bg-violet-100 text-violet-600' },
  email_sent: { icon: Mail, tone: 'bg-indigo-100 text-indigo-600' },
  merged: { icon: GitMerge, tone: 'bg-teal-100 text-teal-700' },
  converted: { icon: ArrowRightCircle, tone: 'bg-cyan-100 text-cyan-600' },
  unconverted: { icon: Undo2, tone: 'bg-amber-100 text-amber-700' },
};

/** A pipeline step's stored codes, in the words the pipeline tracker on the same page uses. */
const PIPELINE_VALUES: Record<string, Record<string, string>> = {
  outreachStatus: OUTREACH_LABELS,
  contactOutcome: OUTCOME_LABELS,
  contractStatus: CONTRACT_LABELS,
  contractSigned: SIGNED_LABELS,
  depositStatus: DEPOSIT_LABELS,
  dropoutReason: DROPOUT_REASON_LABELS,
  rejectionReason: REJECTION_REASON_LABELS,
};

/** A key the catalogue lacks reads as the key itself: then null. */
function known(t: T, key: string): string | null {
  const text = t(key as MessageKey);
  return text === key ? null : text;
}

/**
 * The field's name in the reader's language. One the catalogue does not name yet (a field
 * the server has just started recording) is spelled out from its key, so it still reads.
 */
export function fieldLabel(t: T, field: string): string {
  const named = known(t, `leadHistory.field.${field}`);
  if (named) return named;
  const bare = field.startsWith('pipeline.') ? field.slice('pipeline.'.length) : field;
  const words = bare.replace(/([a-z0-9])([A-Z])/g, '$1 $2').toLowerCase();
  return words.charAt(0).toUpperCase() + words.slice(1);
}

/** A "YYYY-MM-DD" pipeline date as that day where the reader is, not UTC midnight. */
function localDay(value: string): Date {
  const [y = 0, m = 1, d = 1] = value.split('-').map(Number);
  return new Date(y, m - 1, d);
}

/** A value as a person reads it; null for an empty one. */
export function valueText(t: T, formats: Formats, field: string, value?: string | null): string | null {
  if (value === null || value === undefined || value === '') return null;
  if (field === 'kind') return known(t, `leadHistory.kind.${value}`) ?? value;
  if (field === 'language') return LANGUAGE_NAMES[value as Language] ?? value;
  if (field === 'establishmentType') return establishmentTypeOption(value)?.label ?? value;
  if (field.startsWith('pipeline.')) {
    if (value === 'true') return t('common.yes');
    if (value === 'false') return t('common.no');
    const step = field.slice('pipeline.'.length);
    const label = PIPELINE_VALUES[step]?.[value];
    if (label) return label;
    if (/^\d{4}-\d{2}-\d{2}$/.test(value)) return formats.date(localDay(value));
  }
  return value;
}

/**
 * A server time. Every date the API returns is UTC; one written without a zone
 * ("2026-10-17T08:00:00") is read as UTC too, not as local time an hour or two off.
 */
function utc(value: string): Date {
  return new Date(/Z$|[+-]\d{2}:?\d{2}$/.test(value) ? value : `${value}Z`);
}

function Value({ text, emptyLabel, strong }: { text: string | null; emptyLabel: string; strong?: boolean }) {
  if (text === null) {
    return (
      <span className="text-slate-400">
        <span aria-hidden="true">—</span>
        <span className="sr-only">{emptyLabel}</span>
      </span>
    );
  }
  return <span className={strong ? 'text-slate-900' : 'text-slate-500'}>{text}</span>;
}

function ChangeLine({ change, t, formats }: { change: AuditChange; t: T; formats: Formats }) {
  const empty = t('leadHistory.emptyValue');
  return (
    <li className="break-words">
      <span className="font-medium text-slate-700">{t('leadHistory.fieldColon', { field: fieldLabel(t, change.field) })}</span>{' '}
      <Value text={valueText(t, formats, change.field, change.from)} emptyLabel={empty} />
      {' → '}
      <Value text={valueText(t, formats, change.field, change.to)} emptyLabel={empty} strong />
    </li>
  );
}

/** What a line without field changes says: the few the server words in English are named here. */
function titleOf(t: T, event: AuditEvent): string {
  if (event.action === 'created') return t('leadHistory.created');
  if (event.action === 'converted') return t('leadHistory.converted');
  if (event.action === 'unconverted') return t('leadHistory.unconverted');
  return event.summary;
}

/**
 * A lead's history: who changed what on it, from what to what, and when, newest first.
 *
 * It reads the audit trail the server writes as part of every save, so it covers the app,
 * the website, imports and background jobs alike. `refreshKey` changes when the lead does
 * (a pipeline step moves its status, an edit gives it a new version): the list is read
 * again, so the change shows here without a reload.
 */
export function LeadHistory({ leadId, refreshKey }: { leadId: string; refreshKey?: string }) {
  const { t } = useT();
  const formats = useFormat();
  const [rows, setRows] = useState<AuditEvent[] | null>(null);
  const [failed, setFailed] = useState(false);
  const [limit, setLimit] = useState(PAGE);
  const [attempt, setAttempt] = useState(0);
  const [loading, setLoading] = useState(true);

  useEffect(() => {
    let cancelled = false;
    setLoading(true);
    // One more than shown says whether there is more, without a count of its own.
    getAuditLog({ entityType: 'lead', entityId: leadId, limit: Math.min(limit + 1, MAX) })
      .then((list) => {
        if (cancelled) return;
        setRows(Array.isArray(list) ? list : []);
        setFailed(false);
      })
      .catch(() => { if (!cancelled) setFailed(true); })
      .finally(() => { if (!cancelled) setLoading(false); });
    return () => { cancelled = true; };
  }, [leadId, refreshKey, limit, attempt]);

  if (rows === null) {
    if (failed) {
      return (
        <div className="flex flex-wrap items-center justify-between gap-2 text-sm text-slate-600" role="alert">
          <span>{t('leadHistory.loadFailed')}</span>
          <RetryButton onRetry={() => setAttempt((n) => n + 1)} retrying={loading} />
        </div>
      );
    }
    return (
      <p className="flex items-center gap-2 text-sm text-slate-500" role="status">
        <Loader2 className="h-4 w-4 motion-safe:animate-spin" aria-hidden="true" />
        {t('common.loading')}
      </p>
    );
  }

  if (rows.length === 0) {
    return (
      <div className="text-sm">
        <p className="font-medium text-slate-700">{t('leadHistory.empty')}</p>
        <p className="mt-0.5 text-xs text-slate-500">{t('leadHistory.emptyHint')}</p>
      </div>
    );
  }

  const shown = rows.slice(0, limit);
  const more = rows.length > limit;

  return (
    <div>
      <ol className="divide-y divide-slate-100" aria-label={t('leadHistory.listLabel')}>
        {shown.map((event) => {
          const meta = ACTION_ICON[event.action] ?? EDITED;
          const Icon = meta.icon;
          const changes = event.changes ?? [];
          const when = utc(event.createdAtUtc);
          const actor = !event.actorName ? null : event.actorName === 'System' ? t('leadHistory.system') : event.actorName;
          return (
            <li key={event.id} className="flex gap-2.5 py-2.5 first:pt-0 last:pb-0">
              <span className={cn('mt-0.5 flex h-6 w-6 shrink-0 items-center justify-center rounded-full', meta.tone)} aria-hidden="true">
                <Icon className="h-3.5 w-3.5" />
              </span>
              <div className="min-w-0 flex-1 text-sm">
                {changes.length > 0 ? (
                  <ul className="space-y-0.5">
                    {changes.map((change, i) => <ChangeLine key={`${change.field}-${i}`} change={change} t={t} formats={formats} />)}
                  </ul>
                ) : (
                  <p className="break-words text-slate-700">{titleOf(t, event)}</p>
                )}
                <p className="mt-0.5 text-xs text-slate-500">
                  {actor && <>{actor} · </>}
                  <time dateTime={when.toISOString()}>{formats.dateTime(when)}</time>
                </p>
              </div>
            </li>
          );
        })}
      </ol>
      {failed && (
        <div className="mt-2 flex flex-wrap items-center justify-between gap-2 text-xs text-slate-600" role="alert">
          <span>{t('leadHistory.loadFailed')}</span>
          <RetryButton onRetry={() => setAttempt((n) => n + 1)} retrying={loading} />
        </div>
      )}
      {more && (
        <button
          type="button"
          onClick={() => setLimit((n) => Math.min(n + PAGE, MAX))}
          disabled={loading}
          className="mt-3 inline-flex h-8 items-center gap-1.5 rounded-lg border border-slate-200 px-3 text-xs font-semibold text-slate-600 hover:border-slate-300 hover:bg-slate-50 disabled:opacity-60 focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-orange-500"
        >
          {loading && <Loader2 className="h-3.5 w-3.5 motion-safe:animate-spin" aria-hidden="true" />}
          {t('leadHistory.showMore')}
        </button>
      )}
    </div>
  );
}
