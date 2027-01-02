// The next step a lead shows here and the one the server names must agree, case for case.
//
// The server (LeadNextStep.cs) says it to Claude. Both sides run the same inputs from
// nextAction.parity.json and compare the digest of the outcome with the one stored there,
// as leadStatusSync.parity.test.ts does for the status. Change the rule here and this test
// fails until the file is updated; then the C# test fails until the server matches.

import { describe, it, expect } from 'vitest';
import { createHash } from 'node:crypto';
import { mkdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import parity from './nextAction.parity.json';
import { nextActionForLead } from './nextAction';

interface Case {
  pipelineState: string;
  lastContactedAt?: string;
  isConverted?: boolean;
}

/** Every combination of the fields, first field outermost, as the JSON a lead would hold. */
const combined = Object.entries(parity.fields).reduce<string[]>(
  (all, [key, values]) => all.flatMap((parts) =>
    values.map((v) => (v === null ? parts : `${parts}${parts && ','}"${key}":${JSON.stringify(v)}`))),
  [''],
);

describe('nextAction agrees with the server (LeadNextStep.cs)', () => {
  it('names the same next step for every reachable tracker', () => {
    const noon = new Date(`${parity.today}T12:00:00`);
    const cases: Case[] = [...combined.map((parts) => ({ pipelineState: `{${parts}}` })), ...parity.extra];
    const kinds = new Set<string>();

    const lines = cases.map((c) => {
      const step = nextActionForLead({ id: 'lead', name: 'Lead', ...c }, noon);
      kinds.add(step?.kind ?? 'none');
      return [c.pipelineState, ...(step ? [step.phase, step.kind, step.priority, step.action, step.because] : ['none'])].join('\t');
    });

    const dir = process.env.LEAD_STATUS_PARITY_DUMP;
    if (dir) {
      mkdirSync(dir, { recursive: true });
      writeFileSync(join(dir, 'ts-next.txt'), lines.join('\n'), 'utf8');
    }
    expect(kinds.size, 'a step no case reaches would never be compared').toBe(21);
    expect({ cases: lines.length, sha256: createHash('sha256').update(lines.join('\n'), 'utf8').digest('hex') }).toEqual(parity.expected);
  }, 30_000);
});
