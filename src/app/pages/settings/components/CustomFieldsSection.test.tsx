// Settings for the workspace's own fields and tags: every kind of field with what it needs
// (options, a currency, what a link points at, a default), fields put in order and changed
// in place, members only when the club module is on, and tags made, renamed and deleted by
// whoever may.

import { beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { PERMISSION, type Permission } from '@/app/api/organizations';
import { MEMBER_INTERESTS, type CustomFieldDef, type InterestsSetUp, type Tag } from '@/app/api';
import { withQueries } from '@/test/queryWrapper';

const toast = vi.hoisted(() => ({ success: vi.fn(), error: vi.fn() }));
vi.mock('sonner', () => ({ toast }));
const org = vi.hoisted(() => ({ current: null as null | Record<string, unknown> }));
vi.mock('@/app/contexts/OrgContext', () => ({ useOrgOptional: () => org.current, useOrg: () => org.current }));
const modules = vi.hoisted(() => ({ club: true }));
vi.mock('@/app/hooks/useModules', () => ({ useModules: () => ({ sales: true, club: modules.club }) }));
const as = (permissions: Permission[]) => {
  org.current = {
    isReadOnly: false, currentOrgId: 'org-1', organizations: [], hasFetched: true,
    currentOrg: { id: 'org-1', name: 'Pavillon 46', ownerUserId: 'u-owner', isOwner: false, role: 1, permissions, currency: 'CHF', locale: 'de-CH', timeZone: 'Europe/Zurich' },
  };
};
vi.mock('@/app/api/apiClient', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@/app/api/apiClient')>()),
  servesDemoData: () => false,
}));

const api = vi.hoisted(() => ({
  fields: vi.fn<(entity?: string) => Promise<CustomFieldDef[]>>(),
  create: vi.fn<(input: Record<string, unknown>) => Promise<CustomFieldDef>>(),
  update: vi.fn<(id: string, patch: Record<string, unknown>) => Promise<CustomFieldDef>>(),
  reorder: vi.fn<(entity: string, ids: string[]) => Promise<CustomFieldDef[]>>(),
  remove: vi.fn<(id: string) => Promise<boolean>>(),
  setUpInterests: vi.fn<() => Promise<InterestsSetUp>>(),
  tags: vi.fn<() => Promise<Tag[]>>(),
  createTag: vi.fn<(input: { name: string; color?: string }) => Promise<Tag>>(),
  updateTag: vi.fn<(id: string, patch: { name?: string; color?: string }) => Promise<Tag>>(),
}));
vi.mock('@/app/api/customFields', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@/app/api/customFields')>()),
  getFieldDefinitions: (entity?: string) => api.fields(entity),
  createFieldDefinition: (input: Record<string, unknown>) => api.create(input),
  updateFieldDefinition: (id: string, patch: Record<string, unknown>) => api.update(id, patch),
  reorderFieldDefinitions: (entity: string, ids: string[]) => api.reorder(entity, ids),
  deleteFieldDefinition: (id: string) => api.remove(id),
  setUpMemberInterests: () => api.setUpInterests(),
}));
vi.mock('@/app/api/tags', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@/app/api/tags')>()),
  getTags: () => api.tags(),
  createTag: (input: { name: string; color?: string }) => api.createTag(input),
  updateTag: (id: string, patch: { name?: string; color?: string }) => api.updateTag(id, patch),
}));

const { CustomFieldsSection } = await import('./CustomFieldsSection');

// Radix Select asks the browser about pointer capture and scrolling, which happy-dom lacks.
const proto = Element.prototype as unknown as Record<string, unknown>;
proto.hasPointerCapture ??= () => false;
proto.releasePointerCapture ??= () => undefined;
proto.scrollIntoView ??= () => undefined;

const BUDGET: CustomFieldDef = { id: 'f-budget', entityType: 'lead', key: 'budget', label: 'Budget', type: 'number', order: 0 };
const SOURCE: CustomFieldDef = { id: 'f-source', entityType: 'lead', key: 'source', label: 'Source', type: 'select', options: ['Web', 'Fair'], order: 1 };
const VIP: Tag = { id: 't-vip', name: 'VIP', color: 'amber', uses: 2 };

beforeEach(() => {
  vi.clearAllMocks();
  modules.club = true;
  as([PERMISSION.EditRecords, PERMISSION.ManageSettings]);
  api.fields.mockImplementation(async (entity) => (entity === 'lead' ? [BUDGET, SOURCE] : []));
  api.create.mockImplementation(async (input) => ({ ...BUDGET, id: 'f-new', ...input }) as CustomFieldDef);
  api.update.mockImplementation(async (id, patch) => ({ ...BUDGET, id, ...patch }) as CustomFieldDef);
  api.reorder.mockResolvedValue([SOURCE, BUDGET]);
  api.tags.mockResolvedValue([VIP]);
  api.createTag.mockImplementation(async (input) => ({ id: 't-new', name: input.name, color: (input.color ?? 'slate') as Tag['color'], uses: 0 }));
  api.updateTag.mockImplementation(async (id, patch) => ({ ...VIP, id, ...patch }) as Tag);
});

describe("the workspace's own fields", () => {
  it('adds a money field in the currency it is kept in', async () => {
    const user = userEvent.setup();
    render(withQueries(<CustomFieldsSection />));
    await screen.findByText('Budget');

    await user.type(screen.getByLabelText('Label'), 'Annual fee');
    await user.click(screen.getByLabelText('Type'));
    await user.click(await screen.findByRole('option', { name: 'Money' }));
    await user.click(screen.getByRole('button', { name: /add field/i }));
    await waitFor(() => expect(api.create).toHaveBeenCalledWith(expect.objectContaining({
      entityType: 'lead', label: 'Annual fee', type: 'money', currency: 'CHF',
    })));
  });

  it("starts a money field in the workspace's own currency, not always in francs", async () => {
    (org.current!.currentOrg as Record<string, unknown>).currency = 'EUR';
    const user = userEvent.setup();
    render(withQueries(<CustomFieldsSection />));
    await screen.findByText('Budget');

    await user.type(screen.getByLabelText('Label'), 'Annual fee');
    await user.click(screen.getByLabelText('Type'));
    await user.click(await screen.findByRole('option', { name: 'Money' }));
    expect(screen.getByLabelText('Currency')).toHaveTextContent('EUR');
    await user.click(screen.getByRole('button', { name: /add field/i }));
    await waitFor(() => expect(api.create).toHaveBeenCalledWith(expect.objectContaining({ type: 'money', currency: 'EUR' })));
  });

  it('puts fields in order and changes one in place, its default included', async () => {
    const user = userEvent.setup();
    render(withQueries(<CustomFieldsSection />));
    await user.click(await screen.findByRole('button', { name: 'Move Budget down' }));
    await waitFor(() => expect(api.reorder).toHaveBeenCalledWith('lead', ['f-source', 'f-budget']));

    await user.click(screen.getByRole('button', { name: 'Edit Budget' }));
    const form = screen.getByLabelText('Edit Budget');
    await user.clear(within(form).getByLabelText('Label'));
    await user.type(within(form).getByLabelText('Label'), 'Budget (CHF)');
    await user.type(within(form).getByLabelText('Default for new records'), '1000');
    await user.click(within(form).getByRole('button', { name: /save/i }));
    await waitFor(() => expect(api.update).toHaveBeenCalledWith('f-budget', { label: 'Budget (CHF)', required: false, defaultValue: 1000 }));
  });

  it('offers members only with the club module on, and changes nothing for whoever may not manage settings', async () => {
    modules.club = false;
    as([PERMISSION.EditRecords]);
    render(withQueries(<CustomFieldsSection />));
    await screen.findByText('Budget');
    expect(screen.queryByRole('tab', { name: 'Members' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /add field/i })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Edit Budget' })).not.toBeInTheDocument();
    // A tag can still be made by anyone who edits records; renaming one is for a manager.
    expect(screen.getByRole('button', { name: /add tag/i })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Edit VIP' })).not.toBeInTheDocument();
  });
});

describe("a field's options in families", () => {
  const HOBBIES: CustomFieldDef = {
    id: 'f-hobbies', entityType: 'lead', key: 'hobbies', label: 'Hobbies', type: 'multiselect', order: 2,
    options: ['Golf', 'Wine', 'Opera', 'Tennis'],
    optionGroups: [{ name: 'Sport', options: ['Golf', 'Tennis'] }],
  };

  beforeEach(() => {
    api.fields.mockImplementation(async (entity) => (entity === 'lead' ? [BUDGET, SOURCE, HOBBIES] : []));
  });

  it('shows the families on the list, and arranges options into them in the edit form', async () => {
    const user = userEvent.setup();
    render(withQueries(<CustomFieldsSection />));
    expect(await screen.findByText('Sport (2) · Other (2)')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Edit Hobbies' }));
    const form = screen.getByLabelText('Edit Hobbies');
    const families = within(form).getByRole('group', { name: 'Families' });
    // What there is: Sport with its two, and the rest in no family.
    expect(within(families).getByLabelText('Name of family 1')).toHaveValue('Sport');
    expect(within(within(families).getByRole('region', { name: 'Not in a family' })).getAllByRole('combobox').map((s) => s.getAttribute('aria-label')))
      .toEqual(['Family of Wine', 'Family of Opera']);

    await user.click(within(families).getByRole('button', { name: 'Add a family' }));
    await user.type(within(families).getByLabelText('Name of family 2'), 'Culture');
    await user.selectOptions(within(families).getByLabelText('Family of Opera'), 'Culture');
    await user.selectOptions(within(families).getByLabelText('Family of Wine'), 'Culture');
    // Tennis moves out of Sport, into no family.
    await user.selectOptions(within(families).getByLabelText('Family of Tennis'), '');
    // Culture first.
    await user.click(within(families).getByRole('button', { name: 'Move Culture up' }));
    await user.click(within(form).getByRole('button', { name: /save/i }));

    await waitFor(() => expect(api.update).toHaveBeenCalledWith('f-hobbies', expect.objectContaining({
      options: ['Golf', 'Wine', 'Opera', 'Tennis'],
      optionGroups: [{ name: 'Culture', options: ['Wine', 'Opera'] }, { name: 'Sport', options: ['Golf'] }],
    })));
  });

  it('will not save a family without a name, and takes families off when all are removed', async () => {
    const user = userEvent.setup();
    render(withQueries(<CustomFieldsSection />));
    await user.click(await screen.findByRole('button', { name: 'Edit Hobbies' }));
    const form = screen.getByLabelText('Edit Hobbies');
    const families = within(form).getByRole('group', { name: 'Families' });

    await user.click(within(families).getByRole('button', { name: 'Add a family' }));
    await user.click(within(form).getByRole('button', { name: /save/i }));
    expect(toast.error).toHaveBeenCalledWith('Give each family a name, or remove the ones you do not need');
    expect(api.update).not.toHaveBeenCalled();

    await user.click(within(families).getByRole('button', { name: 'Remove the family Family 2' }));
    await user.click(within(families).getByRole('button', { name: 'Remove the family Sport' }));
    // An option renamed in the list of options is a new option: it starts in no family.
    await user.clear(within(form).getByLabelText('Options (comma-separated)'));
    await user.type(within(form).getByLabelText('Options (comma-separated)'), 'Golf, Wine');
    await user.click(within(form).getByRole('button', { name: /save/i }));
    await waitFor(() => expect(api.update).toHaveBeenCalledWith('f-hobbies', expect.objectContaining({
      options: ['Golf', 'Wine'], optionGroups: null,
    })));
  });
});

describe('member interests in one click', () => {
  const made = (entityType: 'member' | 'lead'): CustomFieldDef => ({
    id: `f-${entityType}-interests`, entityType, key: 'interests', label: 'Interests', type: 'multiselect', order: 0,
    options: MEMBER_INTERESTS.flatMap((f) => f.options), optionGroups: MEMBER_INTERESTS.map((f) => ({ ...f, options: [...f.options] })),
  });

  beforeEach(() => {
    api.setUpInterests.mockResolvedValue({
      changed: true,
      fields: [
        { entityType: 'member', created: true, optionsAdded: [], familiesAdded: [], optionsGrouped: [], field: made('member') },
        { entityType: 'lead', created: true, optionsAdded: [], familiesAdded: [], optionsGrouped: [], field: made('lead') },
      ],
    });
  });

  it('says what it will add, and sets it up when asked', async () => {
    const user = userEvent.setup();
    render(withQueries(<CustomFieldsSection />));
    const card = await screen.findByRole('region', { name: 'Set up member interests' });
    expect(card).toHaveTextContent('24 interests in four families: Sport & Wellness, Lifestyle, Culture & Travel and Business & Engagement');

    await user.click(within(card).getByRole('button', { name: 'Set up member interests' }));
    const dialog = await screen.findByRole('alertdialog');
    const adds = within(dialog).getByLabelText('What it adds');
    expect(within(adds).getByText('Culture & Travel')).toBeInTheDocument();
    expect(within(adds).getByText('Classical music & opera, Luxury travel, Hunting & fishing, Family activities')).toBeInTheDocument();
    expect(api.setUpInterests).not.toHaveBeenCalled();

    await user.click(within(dialog).getByRole('button', { name: /set up interests/i }));
    await waitFor(() => expect(api.setUpInterests).toHaveBeenCalledTimes(1));
    expect(toast.success).toHaveBeenCalledWith('Member interests are ready: 24 interests in four families, on members and leads.');
  });

  it('offers to complete a field the club already has, and says what was added', async () => {
    api.fields.mockImplementation(async (entity) => (entity === 'member'
      ? [{ id: 'f-own', entityType: 'member', key: 'interests', label: 'Interests', type: 'multiselect', order: 0, options: ['Wine', 'Chess'] }]
      : []));
    api.setUpInterests.mockResolvedValue({
      changed: true,
      fields: [
        { entityType: 'member', created: false, optionsAdded: MEMBER_INTERESTS.flatMap((f) => f.options).filter((o) => o !== 'Wine'), familiesAdded: MEMBER_INTERESTS.map((f) => f.name), optionsGrouped: ['Wine'], field: made('member') },
        { entityType: 'lead', created: true, optionsAdded: [], familiesAdded: [], optionsGrouped: [], field: made('lead') },
      ],
    });
    const user = userEvent.setup();
    render(withQueries(<CustomFieldsSection />));
    const card = await screen.findByRole('region', { name: 'Complete your member interests' });
    await user.click(within(card).getByRole('button', { name: 'Add what is missing' }));
    expect(await screen.findByRole('alertdialog')).toHaveTextContent('keeps its options and everything already chosen in it');
    await user.click(screen.getByRole('button', { name: /set up interests/i }));
    await waitFor(() => expect(toast.success).toHaveBeenCalledWith(
      'Member interests are set up: added 23 interests and 4 families on members and made the Interests field on leads. Everything already chosen is kept.',
    ));
  });

  it('is not offered once both have the whole catalogue, nor to whoever may not manage settings', async () => {
    api.fields.mockImplementation(async (entity) => (entity === 'member' ? [made('member')] : entity === 'lead' ? [BUDGET, made('lead')] : []));
    const { unmount } = render(withQueries(<CustomFieldsSection />));
    // The leads' Interests field is listed, so both kinds have been read.
    await screen.findByText('Sport & Wellness (8) · Lifestyle (7) · Culture & Travel (4) · Business & Engagement (5)');
    await waitFor(() => expect(api.fields).toHaveBeenCalledWith('member'));
    await new Promise((resolve) => setTimeout(resolve, 0));
    expect(screen.queryByRole('region', { name: /member interests/i })).not.toBeInTheDocument();
    unmount();

    // A read-only role (Miguel's) sees the fields and their families, but no button to change them.
    api.fields.mockImplementation(async (entity) => (entity === 'lead' ? [BUDGET] : []));
    as([PERMISSION.ExportRecords]);
    render(withQueries(<CustomFieldsSection />));
    await screen.findByText('Budget');
    await new Promise((resolve) => setTimeout(resolve, 0));
    expect(screen.queryByRole('button', { name: /set up member interests/i })).not.toBeInTheDocument();
  });

  it('says why when the server refuses', async () => {
    api.setUpInterests.mockRejectedValue(new Error('The leads already have a field “Interests” with the key “interests” that is not a multiple choice, so it can\'t hold the interests. Nothing was changed'));
    const user = userEvent.setup();
    render(withQueries(<CustomFieldsSection />));
    await user.click(within(await screen.findByRole('region', { name: 'Set up member interests' })).getByRole('button', { name: 'Set up member interests' }));
    await user.click(await screen.findByRole('button', { name: /set up interests/i }));
    await waitFor(() => expect(toast.error).toHaveBeenCalledWith(expect.stringContaining('not a multiple choice')));
    expect(screen.getByRole('alertdialog')).toBeInTheDocument();
  });
});

describe("the workspace's tags", () => {
  it('makes a coloured tag and renames one', async () => {
    const user = userEvent.setup();
    render(withQueries(<CustomFieldsSection />));
    await screen.findByText('VIP');

    await user.type(screen.getByLabelText('Name'), 'Board');
    await user.click(screen.getByRole('radio', { name: 'green' }));
    await user.click(screen.getByRole('button', { name: /add tag/i }));
    await waitFor(() => expect(api.createTag).toHaveBeenCalledWith({ name: 'Board', color: 'green' }));

    await user.click(screen.getByRole('button', { name: 'Edit VIP' }));
    const name = screen.getByDisplayValue('VIP');
    await user.clear(name);
    await user.type(name, 'Very important');
    await user.click(screen.getByRole('button', { name: /^save$/i }));
    await waitFor(() => expect(api.updateTag).toHaveBeenCalledWith('t-vip', { name: 'Very important', color: 'amber' }));
  });
});
