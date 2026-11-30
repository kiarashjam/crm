// "Clubs within the club": the members who share an interest. Each option of the members'
// Interests field is a circle, with how many current members are in it, who joined it this
// month, how many have been in lately, and the events whose invitations went to it. A circle's
// drawer lists its members and those events, and offers whoever may act an invitation to an event
// or an email to the whole group, with the audience already chosen.
//
// The club records its members' interests to find what they have in common and bring them
// together: these groups are what keeps members. Nothing showed the groups themselves.

import { useMemo, useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { CalendarHeart, Loader2, Mail, MailPlus, Orbit, Sparkles, UserRound, UsersRound } from 'lucide-react';
import AppHeader from '@/app/components/AppHeader';
import { PageTransition } from '@/app/components/PageTransition';
import { MAIN_CONTENT_ID } from '@/app/components/SkipLink';
import PageHero from '@/app/components/PageHero';
import EmptyState from '@/app/components/EmptyState';
import { LoadFailed } from '@/app/components/LoadFailed';
import { WriteOnly } from '@/app/components/WriteOnly';
import { Button } from '@/app/components/ui/button';
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle } from '@/app/components/ui/dialog';
import { Sheet, SheetContent, SheetDescription, SheetHeader, SheetTitle } from '@/app/components/ui/sheet';
import { cn } from '@/app/components/ui/utils';
import { circleCondition, engagedShare, INTERESTS_FIELD, type Circle, type CircleDetail } from '@/app/api/circles';
import { presetAudienceHref } from '@/app/api/memberAudience';
import { PERMISSION } from '@/app/api/organizations';
import { useCircle, useCircles, useClubEvents } from '@/app/hooks/queries';
import { useMay } from '@/app/hooks/useMay';
import { useFormat } from '@/app/i18n';

const members = (n: number) => `${n.toLocaleString()} member${n === 1 ? '' : 's'}`;

/** The circles under their families, in the order the largest circle of each comes; those in none last. */
function byFamily(circles: Circle[]): { family: string | null; circles: Circle[] }[] {
  if (!circles.some((c) => c.family)) return [{ family: null, circles }];
  const groups = new Map<string | null, Circle[]>();
  for (const circle of circles) {
    const family = circle.family || null;
    groups.set(family, [...(groups.get(family) ?? []), circle]);
  }
  return [...groups.entries()]
    .sort(([a], [b]) => Number(a === null) - Number(b === null))
    .map(([family, list]) => ({ family, circles: list }));
}

function CircleCard({ circle, onOpen }: { circle: Circle; onOpen: () => void }) {
  const share = engagedShare(circle);
  const empty = circle.members === 0;
  return (
    <button
      type="button"
      onClick={onOpen}
      className={cn(
        'group flex h-full w-full flex-col gap-3 rounded-2xl border bg-white p-4 text-left shadow-sm transition hover:-translate-y-0.5 hover:shadow-md focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-amber-500 dark:bg-slate-900',
        empty ? 'border-dashed border-slate-200 dark:border-slate-700' : 'border-slate-200 dark:border-slate-700',
      )}
    >
      <span className="flex items-start justify-between gap-2">
        <span className="font-semibold text-slate-900 group-hover:underline dark:text-slate-100">{circle.name}</span>
        <span className={cn('shrink-0 rounded-full px-2 py-0.5 text-xs font-semibold',
          empty ? 'bg-slate-100 text-slate-500' : 'bg-amber-100 text-amber-800')}>
          {members(circle.members)}
        </span>
      </span>
      <span className="grid grid-cols-3 gap-2 text-xs">
        <span>
          <span className="block text-slate-500">New this month</span>
          <span className="block text-sm font-semibold text-slate-800 dark:text-slate-200">{circle.newThisMonth}</span>
        </span>
        <span>
          <span className="block text-slate-500">Engaged</span>
          <span className="block text-sm font-semibold text-slate-800 dark:text-slate-200">{share === null ? '—' : `${share}%`}</span>
        </span>
        <span>
          <span className="block text-slate-500">Events held</span>
          <span className="block text-sm font-semibold text-slate-800 dark:text-slate-200">{circle.eventsHeld}</span>
        </span>
      </span>
    </button>
  );
}

/** "Invite to an event": the club's published events still to come; each opens its "Invite members" with the circle chosen. */
function EventChooser({ circle, condition, open, onOpenChange }: {
  circle: string; condition: string; open: boolean; onOpenChange: (open: boolean) => void;
}) {
  const events = useClubEvents(open);
  const f = useFormat();
  const coming = useMemo(() => (events.data ?? [])
    .filter((e) => e.status === 'Published' && Date.parse(e.startAtUtc) > Date.now())
    .sort((a, b) => Date.parse(a.startAtUtc) - Date.parse(b.startAtUtc)), [events.data]);
  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent className="sm:max-w-md">
        <DialogHeader>
          <DialogTitle>Invite the {circle} circle to an event</DialogTitle>
          <DialogDescription>Pick the event. Its invitation opens with the members of this circle chosen, and you check who it reaches before anything is sent.</DialogDescription>
        </DialogHeader>
        {events.isPending ? (
          <p className="flex items-center gap-2 text-sm text-slate-500"><Loader2 className="h-4 w-4 animate-spin" aria-hidden /> Loading the events…</p>
        ) : events.isError ? (
          <LoadFailed what="The events" error={events.error} onRetry={() => void events.refetch()} retrying={events.isFetching} />
        ) : coming.length === 0 ? (
          <p className="text-sm text-slate-600">
            No published event is coming up. <Link to="/events" className="font-medium underline underline-offset-2">Create one on the Events page</Link>, then invite the circle from here.
          </p>
        ) : (
          <ul className="max-h-80 divide-y divide-slate-100 overflow-y-auto rounded-xl border border-slate-200" aria-label="Events coming up">
            {coming.map((e) => (
              <li key={e.id}>
                <Link to={presetAudienceHref(`/events/${encodeURIComponent(e.id)}`, [condition])}
                  className="flex items-center justify-between gap-3 px-3 py-2.5 text-sm hover:bg-amber-50 focus-visible:bg-amber-50 focus-visible:outline-none">
                  <span className="min-w-0 truncate font-medium text-slate-900">{e.name}</span>
                  <span className="shrink-0 text-xs text-slate-500">{f.dateTime(e.startAtUtc)}</span>
                </Link>
              </li>
            ))}
          </ul>
        )}
      </DialogContent>
    </Dialog>
  );
}

function CircleDrawer({ option, field, onClose }: { option: string; field: string; onClose: () => void }) {
  const circle = useCircle(option, field);
  const f = useFormat();
  const [choosing, setChoosing] = useState(false);
  const data: CircleDetail | undefined = circle.data;
  const condition = circleCondition(data?.fieldKey ?? field, data?.name ?? option);
  const share = data ? engagedShare({ members: data.members.length, engaged: data.engaged }) : null;

  return (
    <Sheet open={option.length > 0} onOpenChange={(next) => { if (!next) onClose(); }}>
      <SheetContent side="right" className="w-full overflow-y-auto sm:max-w-lg">
        <SheetHeader className="border-b border-slate-100 pr-12">
          <SheetTitle className="flex items-center gap-2 text-lg">
            <Orbit className="h-5 w-5 text-amber-600" aria-hidden /> {data?.name ?? option}
          </SheetTitle>
          <SheetDescription>
            {data
              ? [data.family, members(data.members.length), `${data.newThisMonth} new this month`, share === null ? null : `${share}% engaged`]
                .filter(Boolean).join(' · ')
              : 'Members who share this interest, and the events held for them.'}
          </SheetDescription>
          {data && (
            <WriteOnly permission={PERMISSION.ClubMembers}>
              <div className="mt-2 flex flex-wrap gap-2">
                <Button size="sm" onClick={() => setChoosing(true)} disabled={data.members.length === 0}>
                  <MailPlus className="h-3.5 w-3.5" aria-hidden /> Invite to an event
                </Button>
                {data.members.length === 0 ? (
                  <Button size="sm" variant="outline" disabled><Mail className="h-3.5 w-3.5" aria-hidden /> Email this group</Button>
                ) : (
                  <Button size="sm" variant="outline" asChild>
                    <Link to={presetAudienceHref('/campaigns', [condition])}><Mail className="h-3.5 w-3.5" aria-hidden /> Email this group</Link>
                  </Button>
                )}
              </div>
            </WriteOnly>
          )}
        </SheetHeader>

        <div className="space-y-6 px-4 pb-8">
          {circle.isPending ? (
            <p className="flex items-center gap-2 text-sm text-slate-500"><Loader2 className="h-4 w-4 animate-spin" aria-hidden /> Loading the circle…</p>
          ) : circle.isError || !data ? (
            <LoadFailed what="This circle" error={circle.error} onRetry={() => void circle.refetch()} retrying={circle.isFetching} />
          ) : (
            <>
              <section aria-labelledby="circle-members-heading">
                <h3 id="circle-members-heading" className="mb-2 flex items-center gap-2 text-sm font-semibold text-slate-900">
                  <UsersRound className="h-4 w-4" aria-hidden /> Members
                </h3>
                {data.members.length === 0 ? (
                  <p className="text-sm text-slate-500">No current member has chosen {data.name} yet.</p>
                ) : (
                  <ul className="divide-y divide-slate-100 rounded-xl border border-slate-200" aria-label="Members of the circle">
                    {data.members.map((m) => (
                      <li key={m.id} className="px-3 py-2 text-sm">
                        <Link to={`/members/${encodeURIComponent(m.id)}`} className="font-medium text-slate-900 hover:underline">{m.name}</Link>
                        <p className="text-xs text-slate-500">
                          {[m.tier, m.lastVisitAtUtc ? `last visit ${f.date(m.lastVisitAtUtc)}` : 'no visit recorded',
                            `${m.eventsAttended} event${m.eventsAttended === 1 ? '' : 's'} in the last 6 months`].join(' · ')}
                        </p>
                      </li>
                    ))}
                  </ul>
                )}
              </section>

              <section aria-labelledby="circle-events-heading">
                <h3 id="circle-events-heading" className="mb-2 flex items-center gap-2 text-sm font-semibold text-slate-900">
                  <CalendarHeart className="h-4 w-4" aria-hidden /> Events held for it
                </h3>
                {data.events.length === 0 ? (
                  <p className="text-sm text-slate-500">No event has been held for this circle yet. An event counts once its invitations go to members interested in {data.name}.</p>
                ) : (
                  <ul className="divide-y divide-slate-100 rounded-xl border border-slate-200" aria-label="Events held for the circle">
                    {data.events.map((e) => (
                      <li key={e.eventId} className="px-3 py-2 text-sm">
                        <div className="flex items-baseline justify-between gap-2">
                          <Link to={`/events/${encodeURIComponent(e.eventId)}`} className="min-w-0 truncate font-medium text-slate-900 hover:underline">{e.title}</Link>
                          <span className="shrink-0 text-xs text-slate-500">{f.date(e.startAtUtc)}</span>
                        </div>
                        <p className="text-xs text-slate-600">
                          Invited <strong>{e.invited}</strong> · Coming <strong>{e.coming}</strong> · Came <strong>{e.attended}</strong>
                          {e.status !== 'Published' && <span className="text-slate-400"> · {e.status}</span>}
                        </p>
                      </li>
                    ))}
                  </ul>
                )}
              </section>
            </>
          )}
        </div>
        {data && <EventChooser circle={data.name} condition={condition} open={choosing} onOpenChange={setChoosing} />}
      </SheetContent>
    </Sheet>
  );
}

export default function Circles() {
  const [params, setParams] = useSearchParams();
  const field = params.get('field')?.trim() || INTERESTS_FIELD;
  const opened = params.get('circle') ?? '';
  const circles = useCircles(field);
  const may = useMay();
  const data = circles.data;
  const groups = useMemo(() => byFamily(data?.circles ?? []), [data]);
  const hasFamilies = groups.some((g) => g.family !== null);

  const openCircle = (name: string | null) => {
    const next = new URLSearchParams(params);
    if (name) next.set('circle', name);
    else next.delete('circle');
    setParams(next, { replace: true });
  };

  const withInterest = data ? data.currentMembers - data.withoutInterest : 0;
  const what = (data?.fieldLabel ?? 'interests').toLowerCase();
  // The Members list filtered to current members with nothing in the field: "field is empty".
  const toFill = `/members?status=Active&field=${encodeURIComponent(`${data?.fieldKey ?? field}:empty`)}`;

  return (
    <div className="min-h-screen flex flex-col bg-gradient-subtle">
      <AppHeader />
      <PageTransition>
        <main id={MAIN_CONTENT_ID} className="flex-1 w-full px-[var(--page-padding)] py-[var(--main-block-padding-y)]" tabIndex={-1}>
          <PageHero
            icon={Orbit}
            tone="amber"
            title="Clubs within the club"
            subtitle="Members who share an interest: the clubs within your club. Invite a whole group to an event in one click."
            stats={data?.fieldFound ? [
              { label: 'Circles', value: data.circles.filter((c) => c.members > 0).length, icon: Orbit, tone: 'amber', hint: `of ${data.circles.length} ${what}` },
              {
                label: 'Members in a circle', value: withInterest, icon: UsersRound, tone: 'emerald', hint: `of ${data.currentMembers} current`,
                progress: data.currentMembers > 0 ? withInterest / data.currentMembers : undefined,
              },
              { label: `No ${what} yet`, value: data.withoutInterest, icon: UserRound, tone: 'slate' },
            ] : undefined}
          />

          {circles.isError && (
            <LoadFailed what="The circles" error={circles.error} onRetry={() => void circles.refetch()} retrying={circles.isFetching} stale={!!data} />
          )}
          {circles.isPending ? (
            <div className="flex items-center justify-center py-20 text-slate-500"><Loader2 className="h-6 w-6 animate-spin" aria-label="Loading the circles" /></div>
          ) : data && !data.fieldFound ? (
            <EmptyState
              icon={Sparkles}
              variant="teal"
              title={field === INTERESTS_FIELD ? 'No member interests yet' : `No member field “${field}” with options`}
              description={'Add an Interests field to your members, a list of options such as wine, golf or art, and each option becomes a circle here.'
                + (may(PERMISSION.ManageSettings) ? '' : ' Someone who manages your workspace settings can add it.')}
              actionLabel="Set up member interests"
              actionHref="/settings?tab=customFields"
              actionPermission={PERMISSION.ManageSettings}
            />
          ) : data ? (
            <>
              {data.withoutInterest > 0 && (
                <p role="note" className="mb-5 flex flex-wrap items-center gap-x-2 gap-y-1 rounded-xl border border-amber-200 bg-amber-50 px-4 py-2.5 text-sm text-amber-900">
                  <span>
                    <strong>{members(data.withoutInterest)}</strong> {data.withoutInterest === 1 ? 'has' : 'have'} no {what} recorded yet.
                  </span>
                  <Link to={toFill} className="font-medium underline underline-offset-2">See who on the Members list</Link>
                </p>
              )}
              <div className="space-y-8">
                {groups.map((group) => (
                  <section key={group.family ?? 'all'} aria-label={group.family ?? (hasFamilies ? 'Other interests' : 'Circles')}>
                    {hasFamilies && (
                      <h2 className="mb-3 text-sm font-semibold uppercase tracking-wide text-slate-500">{group.family ?? 'Other interests'}</h2>
                    )}
                    <ul className="grid gap-3 sm:grid-cols-2 xl:grid-cols-3 2xl:grid-cols-4">
                      {group.circles.map((circle) => (
                        <li key={circle.name}><CircleCard circle={circle} onOpen={() => openCircle(circle.name)} /></li>
                      ))}
                    </ul>
                  </section>
                ))}
              </div>
            </>
          ) : null}

          <CircleDrawer option={opened} field={field} onClose={() => openCircle(null)} />
        </main>
      </PageTransition>
    </div>
  );
}
