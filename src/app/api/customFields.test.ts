// A select field's options in their families, as every form and filter shows them, and member
// interests set up in demo mode the way the server sets them up: made once, then only added to.

import { beforeEach, describe, expect, it, vi } from 'vitest';

vi.mock('./apiClient', async (importOriginal) => ({
  ...(await importOriginal<typeof import('./apiClient')>()),
  servesDemoData: () => true,
}));

const {
  createFieldDefinition, getFieldDefinitions, hasInterestsCatalogue, optionSections, setUpMemberInterests, updateFieldDefinition, MEMBER_INTERESTS,
} = await import('./customFields');

beforeEach(() => {
  localStorage.clear();
});

describe('options in families', () => {
  it('shows each family with options in the field’s order, then the rest under Other', () => {
    expect(optionSections({
      options: ['Golf', 'Wine', 'Opera', 'Tennis'],
      optionGroups: [{ name: 'Sport', options: ['Tennis', 'Golf', 'Polo'] }, { name: 'Empty', options: [] }, { name: 'Again', options: ['Golf'] }],
    })).toEqual([
      { name: 'Sport', options: ['Golf', 'Tennis'] },
      { name: 'Other', options: ['Wine', 'Opera'] },
    ]);
  });

  it('shows a field without families as one list with no heading, as it always did', () => {
    expect(optionSections({ options: ['Gold', 'Silver'], optionGroups: null })).toEqual([{ name: null, options: ['Gold', 'Silver'] }]);
    expect(optionSections({ options: [] })).toEqual([]);
  });
});

describe('member interests in demo mode', () => {
  it('makes the field on members and leads once, and doing it again changes nothing', async () => {
    const first = await setUpMemberInterests();
    expect(first.changed).toBe(true);
    expect(first.fields.map((f) => [f.entityType, f.created])).toEqual([['member', true], ['lead', true]]);
    const interests = (await getFieldDefinitions('member')).find((f) => f.key === 'interests');
    expect(interests?.optionGroups?.map((g) => g.name)).toEqual(MEMBER_INTERESTS.map((f) => f.name));
    expect(hasInterestsCatalogue(interests)).toBe(true);

    const again = await setUpMemberInterests();
    expect(again.changed).toBe(false);
    expect((await getFieldDefinitions('member')).filter((f) => f.key === 'interests')).toHaveLength(1);
  });

  it('adds back only what the club’s field lacks, keeping its own options and families', async () => {
    await setUpMemberInterests();
    const made = (await getFieldDefinitions('member')).find((f) => f.key === 'interests')!;
    // The club trimmed it: golf in a family of its own, wine spelled its way, chess added, the rest gone.
    await updateFieldDefinition(made.id, { options: ['wine', 'Golf', 'Chess'], optionGroups: [{ name: 'Outdoors', options: ['Golf'] }] });
    expect(hasInterestsCatalogue((await getFieldDefinitions('member')).find((f) => f.key === 'interests'))).toBe(false);

    const result = await setUpMemberInterests();
    const onMembers = result.fields.find((f) => f.entityType === 'member')!;
    expect(onMembers.created).toBe(false);
    expect(onMembers.optionsAdded).toHaveLength(22);
    expect(onMembers.optionsGrouped).toEqual(['wine']);
    expect(onMembers.field.options?.slice(0, 3)).toEqual(['wine', 'Golf', 'Chess']);
    expect(onMembers.field.optionGroups?.map((g) => g.name)).toEqual(['Outdoors', 'Sport & Wellness', 'Lifestyle', 'Culture & Travel', 'Business & Engagement']);
    expect(onMembers.field.optionGroups?.[2]?.options[0]).toBe('wine');
    expect(result.fields.find((f) => f.entityType === 'lead')?.created).toBe(false);
  });

  it('refuses a field of that key that is not a multiple choice, and changes neither kind', async () => {
    // Demo keys carry a suffix of their own; an older field here has the interests key itself.
    localStorage.setItem('crm.mock.customFieldDefs.v1', JSON.stringify([
      { id: 'cf-old', entityType: 'lead', key: 'interests', label: 'Interests', type: 'text', order: 0 },
    ]));
    await createFieldDefinition({ entityType: 'member', label: 'Locker', type: 'text' });

    await expect(setUpMemberInterests()).rejects.toThrow('not a multiple choice');
    expect((await getFieldDefinitions('member')).map((f) => f.label)).toEqual(['Locker']);
  });
});
