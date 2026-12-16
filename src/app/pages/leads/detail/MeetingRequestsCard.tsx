import { useCallback, useEffect, useMemo, useState } from 'react';
import { CalendarClock, Check, Loader2, MapPin, Phone, Video, X } from 'lucide-react';
import { toast } from 'sonner';
import { ApiError } from '@/app/api/apiClient';
import {
  approveLeadMeeting, declineLeadMeeting, getLeadMeetings, MeetingsNeedServerError,
  type LeadMeeting,
} from '@/app/api/leadMeetings';
import { useFormat, useT, type MessageKey } from '@/app/i18n';
import {
  AlertDialog, AlertDialogAction, AlertDialogCancel, AlertDialogContent, AlertDialogDescription,
  AlertDialogFooter, AlertDialogHeader, AlertDialogTitle,
} from '@/app/components/ui/alert-dialog';
import { Button } from '@/app/components/ui/button';
import { cn } from '@/app/components/ui/utils';

type Decision = 'approve' | 'decline';

const KINDS: Record<string, MessageKey> = {
  video: 'leadMeetings.kind.video',
  address: 'leadMeetings.kind.address',
  hotel: 'leadMeetings.kind.hotel',
  in_person: 'leadMeetings.kind.in_person',
  phone: 'leadMeetings.kind.phone',
};

const STATUSES: Record<string, MessageKey> = {
  requested: 'leadMeetings.status.requested',
  booked: 'leadMeetings.status.booked',
  declined: 'leadMeetings.status.declined',
  cancelled: 'leadMeetings.status.cancelled',
};

/** Why the server refused an answer, in the reader's words. */
const REFUSALS: Record<string, MessageKey> = {
  'Meeting.AlreadyProcessed': 'leadMeetings.error.alreadyAnswered',
  'Meeting.Past': 'leadMeetings.error.past',
  'Meeting.NotSetUp': 'leadMeetings.error.notSetUp',
  'Meeting.SiteUnknown': 'leadMeetings.error.siteUnknown',
  'Meeting.NotFound': 'leadMeetings.error.siteUnknown',
  'Meeting.SiteOutdated': 'leadMeetings.error.siteOutdated',
  'Meeting.SendFailed': 'leadMeetings.error.sendFailed',
};

function refusalKey(err: unknown): MessageKey {
  if (err instanceof MeetingsNeedServerError) return 'leadMeetings.error.needsServer';
  if (err instanceof ApiError) {
    const known = err.code ? REFUSALS[err.code] : undefined;
    if (known) return known;
    if (err.status === 403) return 'leadMeetings.error.notAllowed';
  }
  return 'leadMeetings.error.generic';
}

const isOpen = (meeting: LeadMeeting, now: number) =>
  meeting.status === 'requested' && new Date(meeting.startsAtUtc).getTime() >= now;

/**
 * The meetings this lead asked for on the website. A request waits here for an answer:
 * approving it has the website email the person that the meeting is confirmed, with the time
 * and the place; declining it frees the time and asks them to choose another.
 *
 * The website carries the answer out, so nothing changes here until it has taken it. Shows
 * nothing for a lead who asked for no meeting.
 */
export function MeetingRequestsCard({ leadId, leadName, readOnly, onChanged, className }: {
  leadId: string;
  leadName: string;
  readOnly: boolean;
  /** An answer was taken: the lead's stage and its activity have moved. */
  onChanged?: () => void;
  className?: string;
}) {
  const { t } = useT();
  const format = useFormat();
  const [meetings, setMeetings] = useState<LeadMeeting[]>([]);
  const [asking, setAsking] = useState<{ meeting: LeadMeeting; decision: Decision } | null>(null);
  const [sending, setSending] = useState<{ id: string; decision: Decision } | null>(null);
  const [error, setError] = useState<string | null>(null);
  // Read once per load: a request does not stop being answerable while the page is looked at.
  const [now, setNow] = useState(() => Date.now());

  const load = useCallback(async (signal?: AbortSignal) => {
    try {
      const found = await getLeadMeetings(leadId, { signal });
      if (signal?.aborted) return;
      setMeetings(found);
      setNow(Date.now());
    } catch {
      // The page keeps what it has: a lead's page is not held up by its meetings.
    }
  }, [leadId]);

  useEffect(() => {
    setMeetings([]);
    setError(null);
    const controller = new AbortController();
    void load(controller.signal);
    return () => controller.abort();
  }, [load]);

  // The requests still to answer first, the soonest at the top; then the rest, the latest first.
  const ordered = useMemo(() => {
    const at = (m: LeadMeeting) => new Date(m.startsAtUtc).getTime();
    const open = meetings.filter((m) => isOpen(m, now)).sort((a, b) => at(a) - at(b));
    const rest = meetings.filter((m) => !isOpen(m, now)).sort((a, b) => at(b) - at(a));
    return [...open, ...rest];
  }, [meetings, now]);
  const openCount = useMemo(() => meetings.filter((m) => isOpen(m, now)).length, [meetings, now]);

  /** The day and the time as the person read them on the website: its own clock, not this browser's. */
  const when = useCallback((meeting: LeadMeeting) => {
    const start = new Date(new Date(meeting.startsAtUtc).getTime() + meeting.offsetMinutes * 60_000);
    const day = format.custom(start, { weekday: 'long', day: 'numeric', month: 'long', year: 'numeric', timeZone: 'UTC' });
    const from = format.custom(start, { hour: '2-digit', minute: '2-digit', timeZone: 'UTC' });
    if (!meeting.durationMinutes) return t('leadMeetings.whenNoEnd', { date: day, from });
    const end = new Date(start.getTime() + meeting.durationMinutes * 60_000);
    return t('leadMeetings.when', { date: day, from, to: format.custom(end, { hour: '2-digit', minute: '2-digit', timeZone: 'UTC' }) });
  }, [format, t]);

  async function answer() {
    if (!asking || sending) return;
    const { meeting, decision } = asking;
    setSending({ id: meeting.id, decision });
    setError(null);
    try {
      const result = await (decision === 'approve' ? approveLeadMeeting(meeting.id) : declineLeadMeeting(meeting.id));
      setMeetings((all) => all.map((m) => (m.id === result.meeting.id ? result.meeting : m)));
      setAsking(null);
      const done: MessageKey = decision === 'approve'
        ? (result.emailed ? 'leadMeetings.done.approved' : 'leadMeetings.done.approvedNoEmail')
        : (result.emailed ? 'leadMeetings.done.declined' : 'leadMeetings.done.declinedNoEmail');
      if (result.emailed) toast.success(t(done, { name: leadName }));
      else toast.warning(t(done, { name: leadName }));
      onChanged?.();
    } catch (err) {
      setAsking(null);
      setError(t(refusalKey(err)));
      // Answered meanwhile, here or on the website: show where it stands now.
      if (err instanceof ApiError && err.code === 'Meeting.AlreadyProcessed') {
        await load();
        onChanged?.();
      }
    } finally {
      setSending(null);
    }
  }

  if (ordered.length === 0) return null;

  const kindIcon = (kind: string | null) => {
    if (kind === 'video') return <Video className="h-3.5 w-3.5" aria-hidden="true" />;
    if (kind === 'phone') return <Phone className="h-3.5 w-3.5" aria-hidden="true" />;
    return <MapPin className="h-3.5 w-3.5" aria-hidden="true" />;
  };

  return (
    <section
      aria-labelledby="meeting-requests-heading"
      className={cn(
        'overflow-hidden rounded-2xl border bg-white shadow-sm',
        openCount > 0 ? 'border-amber-300/80 bg-gradient-to-br from-amber-50/80 via-white to-white' : 'border-slate-200',
        className,
      )}
    >
      <div className={cn('flex items-center justify-between gap-3 border-b px-4 py-2.5', openCount > 0 ? 'border-amber-200/80' : 'border-slate-100')}>
        <h3 id="meeting-requests-heading" className={cn('flex items-center gap-1.5 text-[11px] font-semibold uppercase tracking-wider', openCount > 0 ? 'text-amber-800' : 'text-slate-600')}>
          <CalendarClock className="h-3.5 w-3.5" aria-hidden="true" />
          {t('leadMeetings.title')}
        </h3>
        {openCount > 0 && (
          <span className="rounded-full bg-amber-100 px-2 py-0.5 text-[11px] font-semibold text-amber-800">
            {t('leadMeetings.toAnswer', { count: openCount })}
          </span>
        )}
      </div>

      <div className="space-y-3 p-4">
        {openCount > 0 && <p className="text-sm text-slate-600">{t('leadMeetings.intro', { name: leadName })}</p>}

        {error && (
          <p role="alert" className="rounded-lg border border-red-200 bg-red-50 px-3 py-2 text-sm text-red-700">{error}</p>
        )}

        <ul className="space-y-2.5">
          {ordered.map((meeting) => {
            const open = isOpen(meeting, now);
            const unanswered = meeting.status === 'requested' && !open;
            const time = when(meeting);
            const busy = sending?.id === meeting.id;
            const kind = meeting.meetingType ? KINDS[meeting.meetingType] : undefined;
            const status = unanswered ? 'leadMeetings.status.unanswered' : STATUSES[meeting.status];
            return (
              <li
                key={meeting.id}
                className={cn('rounded-xl border px-3.5 py-3', open ? 'border-amber-200 bg-white' : 'border-slate-200 bg-slate-50/60')}
              >
                <div className="flex flex-wrap items-start justify-between gap-x-3 gap-y-1.5">
                  <p className="min-w-0 text-sm font-semibold text-slate-900">{time}</p>
                  <span
                    className={cn(
                      'shrink-0 rounded-full px-2 py-0.5 text-[11px] font-semibold',
                      open && 'bg-amber-100 text-amber-800',
                      meeting.status === 'booked' && 'bg-emerald-100 text-emerald-800',
                      !open && meeting.status !== 'booked' && 'bg-slate-200 text-slate-700',
                    )}
                  >
                    {status ? t(status) : meeting.status}
                  </span>
                </div>

                {(kind || meeting.place || meeting.code) && (
                  <p className="mt-1 flex flex-wrap items-center gap-x-2 gap-y-0.5 text-sm text-slate-600">
                    {kind && (
                      <span className="inline-flex items-center gap-1">
                        {kindIcon(meeting.meetingType)}
                        {t(kind)}
                      </span>
                    )}
                    {meeting.place && <span className="min-w-0 break-words font-medium text-slate-800">{meeting.place}</span>}
                    {meeting.code && <span className="rounded bg-slate-100 px-1.5 py-0.5 text-xs text-slate-600">{t('leadMeetings.code', { code: meeting.code })}</span>}
                  </p>
                )}

                {unanswered && <p className="mt-1.5 text-xs text-slate-500">{t('leadMeetings.past')}</p>}

                {open && (readOnly ? (
                  <p className="mt-2 text-xs text-slate-500">{t('leadMeetings.readOnly')}</p>
                ) : (
                  <div className="mt-3 flex flex-wrap items-center gap-2">
                    <Button
                      type="button"
                      size="sm"
                      disabled={!!sending}
                      aria-label={t('leadMeetings.approveLabel', { when: time })}
                      onClick={() => { setError(null); setAsking({ meeting, decision: 'approve' }); }}
                      className="gap-1.5 bg-emerald-600 text-white hover:bg-emerald-700"
                    >
                      {busy && sending?.decision === 'approve' ? <Loader2 className="h-3.5 w-3.5 animate-spin" aria-hidden="true" /> : <Check className="h-3.5 w-3.5" aria-hidden="true" />}
                      {t('leadMeetings.approve')}
                    </Button>
                    <Button
                      type="button"
                      size="sm"
                      variant="outline"
                      disabled={!!sending}
                      aria-label={t('leadMeetings.declineLabel', { when: time })}
                      onClick={() => { setError(null); setAsking({ meeting, decision: 'decline' }); }}
                      className="gap-1.5"
                    >
                      {busy && sending?.decision === 'decline' ? <Loader2 className="h-3.5 w-3.5 animate-spin" aria-hidden="true" /> : <X className="h-3.5 w-3.5" aria-hidden="true" />}
                      {t('leadMeetings.decline')}
                    </Button>
                  </div>
                ))}
              </li>
            );
          })}
        </ul>

        <p className="text-xs text-slate-500">{t('leadMeetings.siteTime')}</p>
      </div>

      {/* The answer emails the person and cannot be taken back, so it is asked once more. */}
      <AlertDialog open={!!asking} onOpenChange={(next) => { if (!next && !sending) setAsking(null); }}>
        <AlertDialogContent>
          <AlertDialogHeader>
            <AlertDialogTitle>
              {asking?.decision === 'decline' ? t('leadMeetings.confirm.declineTitle') : t('leadMeetings.confirm.approveTitle')}
            </AlertDialogTitle>
            <AlertDialogDescription>
              {asking && t(asking.decision === 'decline' ? 'leadMeetings.confirm.declineBody' : 'leadMeetings.confirm.approveBody', { name: leadName, when: when(asking.meeting) })}
            </AlertDialogDescription>
          </AlertDialogHeader>
          <AlertDialogFooter>
            <AlertDialogCancel disabled={!!sending}>{t('leadMeetings.confirm.back')}</AlertDialogCancel>
            <AlertDialogAction
              disabled={!!sending}
              // The window stays until the website has answered: closing it at once would hide a refusal.
              onClick={(event) => { event.preventDefault(); void answer(); }}
              className={cn('gap-1.5', asking?.decision === 'decline' ? 'bg-red-600 text-white hover:bg-red-700' : 'bg-emerald-600 text-white hover:bg-emerald-700')}
            >
              {sending && <Loader2 className="h-3.5 w-3.5 animate-spin" aria-hidden="true" />}
              {sending
                ? t('leadMeetings.sending')
                : t(asking?.decision === 'decline' ? 'leadMeetings.confirm.decline' : 'leadMeetings.confirm.approve')}
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </section>
  );
}
