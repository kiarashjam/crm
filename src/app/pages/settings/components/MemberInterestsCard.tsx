// One click to give a club its members' interests: an "Interests" multiple choice on members and
// leads, with a catalogue of interests in four families. Knowing what members enjoy is how a club
// brings together those who share it, and those small circles keep people members.

import { useState } from 'react';
import { Heart, Loader2 } from 'lucide-react';
import { toast } from 'sonner';
import { Button } from '@/app/components/ui/button';
import {
  AlertDialog, AlertDialogAction, AlertDialogCancel, AlertDialogContent, AlertDialogDescription,
  AlertDialogFooter, AlertDialogHeader, AlertDialogTitle,
} from '@/app/components/ui/alert-dialog';
import {
  hasInterestsCatalogue, setUpMemberInterests, INTERESTS_KEY, MEMBER_INTERESTS, type InterestsSetUp,
} from '@/app/api';
import { useFieldDefinitions } from '@/app/hooks/queries';

const TOTAL = MEMBER_INTERESTS.reduce((n, family) => n + family.options.length, 0);
const FAMILY_NAMES = MEMBER_INTERESTS.map((f) => f.name);
const NUMBER_WORDS = ['no', 'one', 'two', 'three', 'four', 'five', 'six'];

const listed = (items: string[]) =>
  items.length <= 1 ? (items[0] ?? '') : `${items.slice(0, -1).join(', ')} and ${items[items.length - 1]}`;
const plural = (n: number, one: string, many: string) => `${n} ${n === 1 ? one : many}`;

/** What happened, said plainly: made, added to, or already there. */
export function setUpMessage(result: InterestsSetUp): string {
  if (!result.changed) return 'Member interests were already set up. Nothing was changed.';
  if (result.fields.every((f) => f.created)) {
    return `Member interests are ready: ${TOTAL} interests in ${NUMBER_WORDS[FAMILY_NAMES.length] ?? FAMILY_NAMES.length} families, on members and leads.`;
  }
  const parts = result.fields.map((f) => {
    const who = f.entityType === 'member' ? 'members' : 'leads';
    if (f.created) return `made the Interests field on ${who}`;
    const added = [
      f.optionsAdded.length > 0 ? plural(f.optionsAdded.length, 'interest', 'interests') : null,
      f.familiesAdded.length > 0 ? plural(f.familiesAdded.length, 'family', 'families') : null,
    ].filter(Boolean) as string[];
    return added.length > 0 ? `added ${listed(added)} on ${who}` : null;
  }).filter(Boolean) as string[];
  const done = parts.length > 0 ? listed(parts) : 'put your existing interests in their families';
  return `Member interests are set up: ${done}. Everything already chosen is kept.`;
}

/**
 * The card on the custom fields settings, for whoever may manage them: shown until both members and
 * leads have the whole catalogue in families.
 */
export function MemberInterestsCard() {
  const members = useFieldDefinitions('member');
  const leads = useFieldDefinitions('lead');
  const [open, setOpen] = useState(false);
  const [busy, setBusy] = useState(false);

  if (!members.isSuccess || !leads.isSuccess) return null;
  const onMembers = members.fields.find((f) => f.key === INTERESTS_KEY);
  const onLeads = leads.fields.find((f) => f.key === INTERESTS_KEY);
  if (hasInterestsCatalogue(onMembers) && hasInterestsCatalogue(onLeads)) return null;
  const adding = !!onMembers || !!onLeads;

  const run = async () => {
    setBusy(true);
    try {
      toast.success(setUpMessage(await setUpMemberInterests()));
      setOpen(false);
    } catch (err) {
      toast.error(err instanceof Error && err.message ? err.message : 'Member interests could not be set up');
    } finally {
      setBusy(false);
    }
  };

  return (
    <section className="rounded-2xl border border-fuchsia-200 bg-gradient-to-br from-fuchsia-50 to-white p-4" aria-labelledby="member-interests-title">
      <div className="flex flex-col gap-3 sm:flex-row sm:items-start">
        <span className="flex h-9 w-9 shrink-0 items-center justify-center rounded-xl bg-fuchsia-100 text-fuchsia-700">
          <Heart className="h-4 w-4" aria-hidden />
        </span>
        <div className="min-w-0 flex-1">
          <h3 id="member-interests-title" className="text-sm font-semibold text-slate-800">
            {adding ? 'Complete your member interests' : 'Set up member interests'}
          </h3>
          <p className="mt-1 text-sm text-slate-600">
            Know what your members enjoy, so you can bring together those who share it: a tasting for the wine lovers,
            a golf day for the golfers. This adds an Interests field to members and leads with {TOTAL} interests in
            four families: {listed(FAMILY_NAMES)}.
          </p>
        </div>
        <Button className="shrink-0" onClick={() => setOpen(true)}>
          {adding ? 'Add what is missing' : 'Set up member interests'}
        </Button>
      </div>

      <AlertDialog open={open} onOpenChange={(next) => { if (!busy) setOpen(next); }}>
        <AlertDialogContent className="max-w-lg">
          <AlertDialogHeader>
            <AlertDialogTitle>Set up member interests?</AlertDialogTitle>
            <AlertDialogDescription>
              {adding
                ? 'Your Interests field keeps its options and everything already chosen in it. It gets the interests and families below that it does not have yet, on members and on leads.'
                : 'This adds a multiple choice field called Interests to members and to leads (a lead’s interests come along when they become a member), with these interests:'}
            </AlertDialogDescription>
          </AlertDialogHeader>
          <dl className="max-h-72 space-y-2 overflow-y-auto rounded-lg border border-slate-100 bg-slate-50 p-3 text-sm" aria-label="What it adds">
            {MEMBER_INTERESTS.map((family) => (
              <div key={family.name}>
                <dt className="font-medium text-slate-800">{family.name}</dt>
                <dd className="text-slate-600">{family.options.join(', ')}</dd>
              </div>
            ))}
          </dl>
          <p className="text-xs text-slate-500">You can rename, add or remove interests afterwards, like any field.</p>
          <AlertDialogFooter>
            <AlertDialogCancel disabled={busy}>Cancel</AlertDialogCancel>
            <AlertDialogAction disabled={busy} onClick={(e) => { e.preventDefault(); void run(); }} className="gap-1.5">
              {busy && <Loader2 className="h-4 w-4 animate-spin" aria-hidden />} Set up interests
            </AlertDialogAction>
          </AlertDialogFooter>
        </AlertDialogContent>
      </AlertDialog>
    </section>
  );
}
