// Rules for where a lead dropped out, and what each phase card says about itself.

import { describe, it, expect } from 'vitest';
import {
  lostReason,
  lostPhase,
  phaseCaptions,
  phaseCompletion,
  phaseSteps,
  currentPhase,
  dropoutPhaseFor,
  failurePointFor,
  isReasonRequired,
  isReasonComplete,
  dropoutReasonText,
  dropoutReasonBreakdown,
  reasonTables,
  parsePipeline,
  pipelinePatch,
  applyPipelinePatch,
  isReadyToConvert,
  DROPOUT_REASONS,
  DROPOUT_REASON_LABELS,
  REJECTION_REASONS,
  REJECTION_REASON_LABELS,
  PHASE_TITLES,
  type LeadPipeline,
} from './leadPipeline';
import { defaultFocus } from './usePhaseDisclosure';

/** A pipeline with every phase satisfied. */
const COMPLETE: LeadPipeline = {
  outreachStatus: 'contacted',
  contactOutcome: 'meeting_scheduled',
  meetingDate: '2026-08-20',
  meetingAttended: true,
  stillInterested: true,
  contractStatus: 'yes',
  contractSentDate: '2026-08-22',
  contractSigned: 'yes',
  signatureDate: '2026-08-25',
  depositStatus: 'paid',
  paymentDate: '2026-08-28',
};

describe('lostReason — unchanged by the move to a rule table', () => {
  const CASES: [LeadPipeline, string | null][] = [
    [{ contactOutcome: 'not_interested' }, 'Not interested'],
    [{ stillInterested: false }, 'Not interested after meeting'],
    [{ meetingAttended: false }, 'No-show at meeting'],
    [{ contractStatus: 'profile_rejected' }, 'Profile rejected'],
    [{ contractStatus: 'no_longer_interested' }, 'No longer interested'],
    [{ contractSigned: 'no' }, 'Contract declined'],
    [{}, null],
    [COMPLETE, null],
  ];
  it.each(CASES)('%j → %s', (pipeline, expected) => {
    expect(lostReason(pipeline)).toBe(expected);
  });

  it('still lets a confirmed interest override a no-show', () => {
    // The precedence that keeps the tracker banner agreeing with the lead status.
    const p: LeadPipeline = { meetingAttended: false, stillInterested: true };
    expect(lostReason(p)).toBeNull();
  });
});

describe('lostPhase — the phase that RECORDED the loss', () => {
  it.each([
    [{ contactOutcome: 'not_interested' } as LeadPipeline, 1],
    [{ stillInterested: false } as LeadPipeline, 2],
    [{ meetingAttended: false } as LeadPipeline, 2],
    [{ contractStatus: 'profile_rejected' } as LeadPipeline, 3],
    [{ contractStatus: 'no_longer_interested' } as LeadPipeline, 3],
    [{ contractSigned: 'no' } as LeadPipeline, 4],
  ])('%j → phase %i', (pipeline, expected) => {
    expect(lostPhase(pipeline)).toBe(expected);
  });

  it('is null when the lead has not dropped out', () => {
    expect(lostPhase({})).toBeNull();
    expect(lostPhase(COMPLETE)).toBeNull();
  });

  it('DIVERGES from currentPhase when a later phase records the loss', () => {
    // The bug this function exists to fix: rejecting a profile at Contract while
    // the Meeting phase is still incomplete. Marking the stopped card by current
    // phase would put the rose treatment on Meeting.
    const p: LeadPipeline = { contractStatus: 'profile_rejected' };
    expect(lostPhase(p)).toBe(3);
    expect(currentPhase(p)).toBe(1);
    expect(lostPhase(p)).not.toBe(currentPhase(p));
  });

  it('agrees with lostReason about which rule fired', () => {
    // Two projections of one table: whenever there is a reason there is a phase.
    const STATES: LeadPipeline[] = [
      {}, COMPLETE,
      { contactOutcome: 'not_interested' },
      { meetingAttended: false },
      { meetingAttended: false, stillInterested: true },
      { stillInterested: false },
      { contractStatus: 'profile_rejected' },
      { contractSigned: 'no' },
      { contactOutcome: 'not_interested', depositStatus: 'paid', paymentDate: '2026-08-28' },
    ];
    for (const p of STATES) {
      expect(lostPhase(p) === null).toBe(lostReason(p) === null);
    }
  });
});

describe('phaseCaptions', () => {
  it('returns one caption per phase', () => {
    expect(phaseCaptions({})).toHaveLength(PHASE_TITLES.length);
  });

  it('INVARIANT: a completed phase never says it is waiting on something', () => {
    // The caption reads phaseCompletion() directly, so a green check can never
    // sit beside "Waiting on: …". Swept across a matrix of real pipelines.
    const STATES: LeadPipeline[] = [
      {},
      { outreachStatus: 'attempted_no_answer' },
      { outreachStatus: 'contacted' },
      { outreachStatus: 'contacted', contactOutcome: 'follow_up' },
      { outreachStatus: 'contacted', contactOutcome: 'meeting_scheduled' },
      { outreachStatus: 'contacted', contactOutcome: 'meeting_scheduled', meetingDate: '2026-08-20' },
      { meetingAttended: true },
      { meetingAttended: true, stillInterested: true },
      { contractStatus: 'yes' },
      { contractStatus: 'yes', contractSentDate: '2026-08-22' },
      { contractSigned: 'yes' },
      { contractSigned: 'yes', signatureDate: '2026-08-25' },
      { depositStatus: 'paid' },
      { depositStatus: 'paid', paymentDate: '2026-08-28' },
      COMPLETE,
    ];
    for (const p of STATES) {
      const done = phaseCompletion(p);
      const captions = phaseCaptions(p);
      done.forEach((isDone, i) => {
        if (isDone) {
          expect(captions[i], `${JSON.stringify(p)} phase ${i + 1}`).not.toMatch(/waiting on/i);
        }
      });
    }
  });

  it('names what is outstanding on the phase in progress', () => {
    expect(phaseCaptions({ outreachStatus: 'contacted' })[0]).toMatch(/result of contact/i);
    expect(phaseCaptions({ meetingAttended: true })[1]).toMatch(/still interested/i);
    expect(phaseCaptions({ contractSigned: 'yes' })[3]).toMatch(/signature date/i);
  });

  it('reports what happened on a completed phase, with the date', () => {
    const captions = phaseCaptions(COMPLETE);
    expect(captions[1]).toBe('Attended · still interested');
    // Rendered in the runner's locale; assert on the day number rather than a format.
    expect(captions[2]).toMatch(/Contract sent .*22/);
    expect(captions[4]).toMatch(/Deposit paid .*28/);
  });

  it('shows the drop-out reason on the phase that recorded it', () => {
    const p: LeadPipeline = { contractStatus: 'profile_rejected' };
    // Phase 3 (index 2), not the current phase. A rejection now owes a reason too,
    // so the caption says one is outstanding rather than reading as settled.
    expect(phaseCaptions(p)[2]).toBe('Profile rejected · waiting on: a reason');
    expect(phaseCaptions({ ...p, rejectionReason: 'no_capacity' })[2])
      .toBe('Profile rejected · No capacity / waiting list');
  });

  it('renders a date as the day it was picked, not the day before', () => {
    // A bare YYYY-MM-DD parses as UTC midnight and slips a day in any negative
    // offset. The caption pins the time to keep it local.
    expect(phaseCaptions({ contractStatus: 'yes', contractSentDate: '2026-08-22' })[2]).toMatch(/22/);
  });

  it('drops the date rather than rendering "Invalid Date" when it cannot be parsed', () => {
    // `phaseCompletion` only checks that the date is truthy, so a garbage value
    // still marks the phase done. The caption must degrade to the bare fact
    // rather than leaking "Invalid Date" into the UI.
    const p: LeadPipeline = { contractStatus: 'yes', contractSentDate: 'not-a-date' };
    expect(phaseCompletion(p)[2]).toBe(true);
    expect(phaseCaptions(p)[2]).toBe('Contract sent');
    expect(phaseCaptions(p).join(' ')).not.toMatch(/Invalid Date|NaN/);
  });
});

/** A spread of pipelines covering every branch the two functions can take. */
const MATRIX: LeadPipeline[] = [
  {},
  COMPLETE,
  { outreachStatus: 'attempted_no_answer' },
  { outreachStatus: 'contacted' },
  { outreachStatus: 'contacted', contactOutcome: 'follow_up' },
  { outreachStatus: 'contacted', contactOutcome: 'not_interested' },
  { outreachStatus: 'contacted', contactOutcome: 'meeting_scheduled' },
  { outreachStatus: 'contacted', contactOutcome: 'meeting_scheduled', meetingDate: '2026-08-20' },
  { meetingAttended: true },
  { meetingAttended: false },
  { meetingAttended: true, stillInterested: false },
  { meetingAttended: true, stillInterested: true },
  { contractStatus: 'to_be_sent' },
  { contractStatus: 'profile_rejected' },
  { contractStatus: 'yes' },
  { contractStatus: 'yes', contractSentDate: '2026-08-22' },
  { contractSigned: 'pending' },
  { contractSigned: 'no' },
  { contractSigned: 'yes', signatureDate: '2026-08-25' },
  { depositPaid: false },
  { depositStatus: 'paid' },
  { depositStatus: 'paid', paymentDate: '2026-08-28' },
];

describe('phaseSteps', () => {
  it('INVARIANT: a phase is complete exactly when all of its steps are done', () => {
    // The folded card's dots and the card's own emerald check are two readings
    // of the same fact. If these ever disagree, one of them is lying to the user.
    for (const p of MATRIX) {
      const complete = phaseCompletion(p);
      phaseSteps(p).forEach((steps, i) => {
        expect(steps.every((s) => s.done), `${JSON.stringify(p)} phase ${i + 1}`).toBe(complete[i]);
      });
    }
  });

  it('returns one group per phase, none of them empty', () => {
    const groups = phaseSteps({});
    expect(groups).toHaveLength(PHASE_TITLES.length);
    for (const g of groups) expect(g.length).toBeGreaterThan(0);
  });

  it('distinguishes "answered but not advancing" from "untouched"', () => {
    // The reason the dots have three states rather than two: "To be sent" is a
    // real answer that leaves the phase incomplete, and a folded card that drew
    // it as blank would look like nobody had touched the contract at all.
    const [status] = phaseSteps({ contractStatus: 'to_be_sent' })[2]!;
    expect(status).toEqual({ label: 'Contract status', done: false, value: 'To be sent' });

    const [untouched] = phaseSteps({})[2]!;
    expect(untouched!.value).toBeNull();
    expect(untouched!.done).toBe(false);
  });

  it('never leaks an unparseable date into a summary', () => {
    const steps = phaseSteps({ contractStatus: 'yes', contractSentDate: 'not-a-date' })[2]!;
    // Truthy, so the phase counts as done — but there is no date worth showing.
    expect(steps[1]).toEqual({ label: 'Sent date', done: true, value: null });
  });
});

describe('defaultFocus — which card opens by itself', () => {
  it('opens the phase in progress', () => {
    expect(defaultFocus({ currentPhase: 4, lostPhase: null, complete: false })).toBe(3);
  });

  it('opens the phase that STOPPED the pipeline, not the current one', () => {
    // `{ contractStatus: 'profile_rejected' }` is current phase 1, lost at 3.
    // Opening phase 1 would show an empty outreach form while the reason the
    // lead is dead sits folded away two cards below.
    const p: LeadPipeline = { contractStatus: 'profile_rejected' };
    expect(currentPhase(p)).toBe(1);
    expect(defaultFocus({ currentPhase: currentPhase(p), lostPhase: lostPhase(p), complete: false })).toBe(2);
  });

  it('opens nothing at all when the pipeline is finished', () => {
    // Every card is a summary; the convert action is the only thing left to do.
    expect(defaultFocus({ currentPhase: 5, lostPhase: null, complete: true })).toBeNull();
  });

  it('always names a real phase for any reachable pipeline', () => {
    for (const p of MATRIX) {
      const focus = defaultFocus({
        currentPhase: currentPhase(p),
        lostPhase: lostPhase(p),
        complete: phaseCompletion(p).every(Boolean),
      });
      if (focus !== null) {
        expect(focus, JSON.stringify(p)).toBeGreaterThanOrEqual(0);
        expect(focus, JSON.stringify(p)).toBeLessThan(PHASE_TITLES.length);
      }
    }
  });
});

describe('drop-out reason capture', () => {
  const MET_NO: LeadPipeline = { meetingAttended: true, stillInterested: false };
  const CONTRACT_NO: LeadPipeline = { contractStatus: 'no_longer_interested' };

  it('asks for a reason at EVERY phase a lead can fail at', () => {
    // Phase 1 was the largest source of drop-off and used to be the one nobody
    // could report on, because it never asked.
    expect(dropoutPhaseFor({ contactOutcome: 'not_interested' })).toBe(1);
    expect(dropoutPhaseFor(MET_NO)).toBe(2);
    expect(dropoutPhaseFor(CONTRACT_NO)).toBe(3);
    expect(dropoutPhaseFor({ contractSigned: 'no' })).toBe(4);
    // Phase 5 could not express a failure at all until the deposit went tri-state.
    expect(dropoutPhaseFor({ depositStatus: 'not_paid' })).toBe(5);

    // Us rejecting them is still a failure — it just draws on a different list.
    expect(failurePointFor({ contractStatus: 'profile_rejected' }))
      .toEqual({ phase: 3, kind: 'rejection', label: 'Profile rejected' });

    // A bare no-show is NOT a failure: a missed meeting usually needs
    // rescheduling, and every phase now has an explicit way to say "they are out".
    expect(dropoutPhaseFor({ meetingAttended: false })).toBeNull();
    expect(dropoutPhaseFor({ depositStatus: 'pending' })).toBeNull();
    expect(dropoutPhaseFor({})).toBeNull();
  });

  it('reports the DEEPEST failure, because that is where the lead stopped', () => {
    // Both recorded: they lost interest at the meeting, and later the contract
    // was never signed. The newer fact describes where it actually ended.
    expect(dropoutPhaseFor({ stillInterested: false, contractSigned: 'no' })).toBe(4);
  });

  it('keeps the two vocabularies apart', () => {
    // A rejection cannot be satisfied by a drop-out reason left over from an
    // earlier phase, and vice versa — they answer different questions.
    expect(isReasonComplete({ contractStatus: 'profile_rejected', dropoutReason: 'too_soon' }))
      .toBe(false);
    expect(isReasonComplete({ contractStatus: 'profile_rejected', rejectionReason: 'no_capacity' }))
      .toBe(true);
    expect(isReasonComplete({ contractSigned: 'no', rejectionReason: 'no_capacity' })).toBe(false);
    expect(isReasonComplete({ contractSigned: 'no', dropoutReason: 'too_soon' })).toBe(true);
  });

  it('INVARIANT: "Other" needs typing in both vocabularies', () => {
    expect(isReasonComplete({ contractStatus: 'profile_rejected', rejectionReason: 'other' }))
      .toBe(false);
    expect(isReasonComplete({
      contractStatus: 'profile_rejected', rejectionReason: 'other', rejectionReasonOther: '  ',
    })).toBe(false);
    expect(isReasonComplete({
      contractStatus: 'profile_rejected', rejectionReason: 'other', rejectionReasonOther: 'court case',
    })).toBe(true);
  });

  it('is satisfied only when the answer is actually complete', () => {
    expect(isReasonRequired({})).toBe(false);
    expect(isReasonComplete({})).toBe(true);

    expect(isReasonComplete(MET_NO)).toBe(false);
    expect(isReasonComplete({ ...MET_NO, dropoutReason: 'too_soon' })).toBe(true);
  });

  it('INVARIANT: "Other" with nothing typed is NOT complete', () => {
    // The precise hole this check exists to close — picking Other and moving on
    // would otherwise pass as a recorded reason while explaining nothing.
    expect(isReasonComplete({ ...MET_NO, dropoutReason: 'other' })).toBe(false);
    expect(isReasonComplete({ ...MET_NO, dropoutReason: 'other', dropoutReasonOther: '   ' })).toBe(false);
    expect(isReasonComplete({ ...MET_NO, dropoutReason: 'other', dropoutReasonOther: 'Moving abroad' })).toBe(true);
  });

  it('renders the free text as the reason when Other is chosen', () => {
    expect(dropoutReasonText({ ...MET_NO, dropoutReason: 'not_within_budget' })).toBe('Membership Fee Considered Too High');
    expect(dropoutReasonText({ ...MET_NO, dropoutReason: 'other', dropoutReasonOther: 'Moving abroad' })).toBe('Moving abroad');
    expect(dropoutReasonText({ ...MET_NO, dropoutReason: 'other' })).toBeNull();
    expect(dropoutReasonText({})).toBeNull();
  });

  it('offers exactly the agreed nine options, in the agreed order, once', () => {
    // The list as the client wrote it, word for word. Pinned on the LABELS rather
    // than the codes because the labels are what was asked for; the codes are an
    // implementation detail (see the next test for why four of them are older
    // than their wording).
    expect(DROPOUT_REASONS.map((r) => DROPOUT_REASON_LABELS[r])).toEqual([
      'No Response',
      'Relocating Outside Switzerland',
      'Membership Fee Considered Too High',
      'Project Did Not Meet Expectations',
      'Children Not Permitted',
      'Location Considered Too Far',
      'Unable to Commit or Plan This Far in Advance',
      'Insufficient Time to Justify Membership',
      'Other Reason',
    ]);
    expect(new Set(DROPOUT_REASONS).size).toBe(DROPOUT_REASONS.length);
    // "Other" stays last and keeps its mandatory free-text box.
    expect(DROPOUT_REASONS[DROPOUT_REASONS.length - 1]).toBe('other');
  });

  it('INVARIANT: every code ever saved still reads as a reason', () => {
    // These four are every drop-out code this application has EVER written —
    // the list held exactly these from the day it was introduced until it was
    // replaced. Leads in the database carry them in their pipeline JSON.
    //
    // Replacing the list must not orphan them. Each had a direct equivalent in
    // the new list, so each kept its code and took the new wording. If one of
    // these is ever dropped from DROPOUT_REASONS, every lead holding it loses
    // its reason on screen and grows a report column no menu can produce.
    const everSaved = ['has_kids', 'not_within_budget', 'too_soon', 'other'] as const;
    for (const code of everSaved) {
      expect(DROPOUT_REASONS).toContain(code);
      expect(DROPOUT_REASON_LABELS[code]).toBeTruthy();
    }
    // And each now reads as its equivalent, not as something unrelated.
    expect(DROPOUT_REASON_LABELS.has_kids).toMatch(/children/i);
    expect(DROPOUT_REASON_LABELS.not_within_budget).toMatch(/fee|too high/i);
    expect(DROPOUT_REASON_LABELS.too_soon).toMatch(/unable to commit|in advance/i);
    expect(DROPOUT_REASON_LABELS.other).toMatch(/^other/i);
  });

  it('a lead recorded under the old wording reads in the new wording', () => {
    // The end-to-end version of the invariant above: a pipeline exactly as it was
    // saved before the list changed still produces a readable reason and still
    // counts as having one.
    const savedBeforeTheChange = parsePipeline(JSON.stringify({
      contractStatus: 'no_longer_interested', dropoutReason: 'too_soon', dropoutReasonPhase: 3,
    }));
    expect(isReasonComplete(savedBeforeTheChange)).toBe(true);
    expect(dropoutReasonText(savedBeforeTheChange))
      .toBe('Unable to Commit or Plan This Far in Advance');
  });

  it('says on the card that a reason is still owed', () => {
    expect(phaseCaptions(MET_NO)[1]).toBe('Not interested after meeting · waiting on: a reason');
    expect(phaseCaptions({ ...MET_NO, dropoutReason: 'insufficient_time' })[1])
      .toBe('Not interested after meeting · Insufficient Time to Justify Membership');
    expect(phaseCaptions(CONTRACT_NO)[2]).toBe('No longer interested · waiting on: a reason');
  });
});

describe('dropoutReasonBreakdown', () => {
  it('splits reasons by the phase they were logged at', () => {
    const rows = dropoutReasonBreakdown([
      { meetingAttended: true, stillInterested: false, dropoutReason: 'too_soon', dropoutReasonPhase: 2 },
      { meetingAttended: true, stillInterested: false, dropoutReason: 'has_kids', dropoutReasonPhase: 2 },
      { contractStatus: 'no_longer_interested', dropoutReason: 'not_within_budget', dropoutReasonPhase: 3 },
      {},                                        // not a drop-out at all
      { contractStatus: 'profile_rejected' },     // our decision, not theirs
    ]);
    const meeting = rows.find((r) => r.phase === 2)!;
    const contract = rows.find((r) => r.phase === 3)!;

    expect(meeting.total).toBe(2);
    expect(meeting.counts.too_soon).toBe(1);
    expect(meeting.counts.has_kids).toBe(1);
    expect(contract.total).toBe(1);
    expect(contract.counts.not_within_budget).toBe(1);
  });

  it('counts an unexplained drop-out as missing rather than hiding it', () => {
    // A stage with drop-outs but no reasons is a data-collection problem. Making
    // the chart look complete would bury exactly the thing worth acting on.
    const rows = dropoutReasonBreakdown([
      { meetingAttended: true, stillInterested: false },
      { meetingAttended: true, stillInterested: false, dropoutReason: 'other' }, // no text
    ]);
    const meeting = rows.find((r) => r.phase === 2)!;
    expect(meeting.total).toBe(2);
    expect(meeting.missing).toBe(2);
    expect(meeting.counts.other).toBe(0);
  });

  it('still counts rows written before the phase tag existed', () => {
    // Legacy pipelines have a reason but no dropoutReasonPhase. Attributing them
    // to the phase that currently shows the drop-out keeps the totals honest.
    const rows = dropoutReasonBreakdown([
      { meetingAttended: true, stillInterested: false, dropoutReason: 'too_soon' },
      { contractStatus: 'no_longer_interested', dropoutReason: 'has_kids' },
    ]);
    expect(rows.find((r) => r.phase === 2)!.counts.too_soon).toBe(1);
    expect(rows.find((r) => r.phase === 3)!.counts.has_kids).toBe(1);
  });

  it('reports nothing when there is nothing to report', () => {
    // Rows are created for the failures that actually occurred, rather than
    // pre-seeding ten empty rows for five phases times two vocabularies.
    expect(dropoutReasonBreakdown([])).toEqual([]);
  });

  it('covers every phase, and keeps our decisions apart from theirs', () => {
    const rows = dropoutReasonBreakdown([
      { contactOutcome: 'not_interested', dropoutReason: 'too_soon', dropoutReasonPhase: 1 },
      { contractSigned: 'no', dropoutReason: 'not_within_budget', dropoutReasonPhase: 4 },
      { depositStatus: 'not_paid', dropoutReason: 'has_kids', dropoutReasonPhase: 5 },
      { contractStatus: 'profile_rejected', rejectionReason: 'no_capacity' },
      { contractStatus: 'no_longer_interested', dropoutReason: 'too_soon', dropoutReasonPhase: 3 },
    ]);

    // Phase order, drop-outs before rejections within a phase.
    expect(rows.map((r) => `${r.phase}:${r.kind}`))
      .toEqual(['1:dropout', '3:dropout', '3:rejection', '4:dropout', '5:dropout']);

    // Our own decision is its own row, with its own vocabulary — putting
    // "no capacity" in the same bucket as "not within budget" would read as
    // customer sentiment.
    const rejection = rows.find((r) => r.kind === 'rejection')!;
    expect(rejection.counts.no_capacity).toBe(1);
    expect(rejection.counts).not.toHaveProperty('too_soon');
  });

  it('does not let one lead be counted twice', () => {
    // Both negatives recorded on one lead. It is one departure, not two.
    const rows = dropoutReasonBreakdown([
      { stillInterested: false, contractStatus: 'no_longer_interested', dropoutReason: 'too_soon', dropoutReasonPhase: 2 },
    ]);
    expect(rows.reduce((n, r) => n + r.total, 0)).toBe(1);
  });
});

describe('reasonTables — one table per vocabulary', () => {
  // The report used to render every breakdown row under the drop-out columns.
  // A rejection row's counts are keyed by REJECTION codes, so every lookup missed:
  // a rejected lead showed as a row of dashes, its recorded reason appeared
  // nowhere, and it was summed into "drop-outs have no reason" as though it were
  // one. These pin the split that the report now renders from.
  const leads: LeadPipeline[] = [
    { contractStatus: 'no_longer_interested', dropoutReason: 'too_soon', dropoutReasonPhase: 3 },
    { contractStatus: 'profile_rejected', rejectionReason: 'does_not_meet_criteria' },
    { contractStatus: 'profile_rejected', rejectionReason: 'does_not_meet_criteria' },
    { contractStatus: 'profile_rejected', rejectionReason: 'no_capacity' },
    { contractStatus: 'profile_rejected' }, // rejected, reason not given yet
  ];
  const tables = reasonTables(dropoutReasonBreakdown(leads));

  it('a rejection lands in the rejection table, under its own reason', () => {
    expect(tables.rejection.rows).toHaveLength(1);
    const row = tables.rejection.rows[0]!;
    expect(row.kind).toBe('rejection');
    expect(row.counts.does_not_meet_criteria).toBe(2);
    expect(row.counts.no_capacity).toBe(1);
  });

  it('each table offers its own vocabulary as columns — never the other one', () => {
    expect(tables.rejection.columns.map((c) => c.label)).toEqual(
      REJECTION_REASONS.map((r) => REJECTION_REASON_LABELS[r]));
    expect(tables.dropout.columns.map((c) => c.label)).toEqual(
      DROPOUT_REASONS.map((r) => DROPOUT_REASON_LABELS[r]));
    // The labels a reader would look for are in the right table and only there.
    const rejectionLabels = tables.rejection.columns.map((c) => c.label);
    const dropoutLabels = tables.dropout.columns.map((c) => c.label);
    expect(rejectionLabels).toContain('Does not meet membership criteria');
    expect(dropoutLabels).not.toContain('Does not meet membership criteria');
    expect(rejectionLabels).not.toContain('Unable to Commit or Plan This Far in Advance');
  });

  it('INVARIANT: every count in a row has a column to show it in', () => {
    // The bug, stated generally. A count keyed by something outside its table's
    // columns is a recorded reason the page cannot display.
    for (const table of [tables.dropout, tables.rejection]) {
      const columns = new Set(table.columns.map((c) => c.key));
      for (const row of table.rows) {
        for (const [key, n] of Object.entries(row.counts)) {
          if (n > 0) expect(columns, `${table.kind} count "${key}" has no column`).toContain(key);
        }
      }
    }
  });

  it('a drop-out stays in the drop-out table', () => {
    expect(tables.dropout.rows).toHaveLength(1);
    expect(tables.dropout.rows[0]!.kind).toBe('dropout');
    expect(tables.dropout.rows[0]!.counts.too_soon).toBe(1);
  });

  it('totals are per table, so rejections no longer swell the drop-out footnote', () => {
    expect(tables.dropout.total).toBe(1);
    expect(tables.dropout.missing).toBe(0);
    expect(tables.rejection.total).toBe(4);
    expect(tables.rejection.missing).toBe(1);
  });

  it('rows within a table are unique by phase and kind, so they can key a list', () => {
    // Phase 3 holds a drop-out row AND a rejection row; keyed by phase alone the
    // two collided.
    const all = [...tables.dropout.rows, ...tables.rejection.rows];
    const keys = all.map((r) => `${r.phase}:${r.kind}`);
    expect(new Set(keys).size).toBe(keys.length);
    expect(all.filter((r) => r.phase === 3)).toHaveLength(2);
  });

  it('with no rejections, the rejection table is empty rather than absent', () => {
    const none = reasonTables(dropoutReasonBreakdown([leads[0]!]));
    expect(none.rejection.rows).toEqual([]);
    expect(none.rejection.total).toBe(0);
    // Its columns are still defined, so the shape never depends on the data.
    expect(none.rejection.columns.length).toBe(REJECTION_REASONS.length);
  });
});

describe('pipelinePatch — only what the edit changed', () => {
  it('sends the steps whose value changed and leaves out the ones that did not', () => {
    expect(pipelinePatch(
      { outreachStatus: 'contacted', contactOutcome: 'follow_up' },
      { outreachStatus: 'contacted', contactOutcome: 'meeting_scheduled', meetingDate: '2026-11-20' },
    )).toEqual({ contactOutcome: 'meeting_scheduled', meetingDate: '2026-11-20' });
  });

  it('sends a step taken off as null, so the server removes it too', () => {
    expect(pipelinePatch({ meetingDate: '2026-11-20', meetingAttended: true }, { meetingAttended: true }))
      .toEqual({ meetingDate: null });
  });

  it('sends nothing when nothing changed', () => {
    expect(pipelinePatch(COMPLETE, { ...COMPLETE })).toEqual({});
  });

  it('counts false as a value, not as taken off', () => {
    expect(pipelinePatch({ meetingAttended: true }, { meetingAttended: false })).toEqual({ meetingAttended: false });
  });
});

describe('applyPipelinePatch — demo mode merges as the server does', () => {
  it('replaces the steps sent, removes the nulls and keeps the rest', () => {
    const stored = JSON.stringify({ outreachStatus: 'contacted', contractStatus: 'yes', meetingDate: '2026-11-20' });

    expect(JSON.parse(applyPipelinePatch(stored, JSON.stringify({ meetingDate: null, meetingAttended: true }))))
      .toEqual({ outreachStatus: 'contacted', contractStatus: 'yes', meetingAttended: true });
  });

  it('starts from empty when nothing readable is stored', () => {
    expect(JSON.parse(applyPipelinePatch(undefined, '{"outreachStatus":"contacted"}'))).toEqual({ outreachStatus: 'contacted' });
    expect(JSON.parse(applyPipelinePatch('{broken', '{"outreachStatus":"contacted"}'))).toEqual({ outreachStatus: 'contacted' });
  });

  it('round-trips with pipelinePatch: base plus the change is the next pipeline', () => {
    const base: LeadPipeline = { outreachStatus: 'contacted', contactOutcome: 'follow_up', meetingDate: '2026-11-20' };
    const next: LeadPipeline = { outreachStatus: 'contacted', contactOutcome: 'meeting_scheduled', meetingAttended: true };

    expect(parsePipeline(applyPipelinePatch(JSON.stringify(base), JSON.stringify(pipelinePatch(base, next))))).toEqual(next);
  });
});

// A workspace can ask that a lead be signed and paid before it is converted. The rule is
// the same on the server (LeadPhases.ReadyToConvert), which is the one that refuses.
describe('isReadyToConvert — the signature and the deposit, each with its date', () => {
  const SIGNED_AND_PAID: LeadPipeline = {
    contractSigned: 'yes', signatureDate: '2026-08-25', depositStatus: 'paid', paymentDate: '2026-08-28',
  };

  it('is ready once both are recorded, whatever the first three phases say', () => {
    expect(isReadyToConvert(SIGNED_AND_PAID)).toBe(true);
    expect(isReadyToConvert(COMPLETE)).toBe(true);
  });

  it.each([
    ['nothing recorded', {}],
    ['signed, not paid', { contractSigned: 'yes', signatureDate: '2026-08-25' }],
    ['paid, not signed', { depositStatus: 'paid', paymentDate: '2026-08-28' }],
    ['no signature date', { ...SIGNED_AND_PAID, signatureDate: undefined }],
    ['no payment date', { ...SIGNED_AND_PAID, paymentDate: undefined }],
    ['signature pending', { ...SIGNED_AND_PAID, contractSigned: 'pending' }],
    ['deposit pending', { ...SIGNED_AND_PAID, depositStatus: 'pending' }],
    ['contract declined', { ...SIGNED_AND_PAID, contractSigned: 'no' }],
    ['deposit never paid', { ...SIGNED_AND_PAID, depositStatus: 'not_paid' }],
  ] as [string, LeadPipeline][])('is not ready: %s', (_name, pipeline) => {
    expect(isReadyToConvert(pipeline)).toBe(false);
  });

  it('reads what a lead stores', () => {
    expect(isReadyToConvert(parsePipeline(JSON.stringify(SIGNED_AND_PAID)))).toBe(true);
    expect(isReadyToConvert(parsePipeline(null))).toBe(false);
    expect(isReadyToConvert(parsePipeline('not json'))).toBe(false);
  });
});
