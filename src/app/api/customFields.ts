// Custom fields.
//
// Lets each workspace extend its leads, contacts, companies, deals and club members with
// fields of its own. Definitions live per kind of record; each value is kept on the server
// as a typed row of its own, so lists can filter and sort by it (see flexFilters.ts). Demo
// mode keeps both in this browser.

import { apiWithFallback, authFetch, authFetchJson, ensureOk, type RequestOptions } from './apiClient';
import { createMockStore, mockId } from './mockStore';

function delay(ms: number): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

export type CustomFieldEntity = 'lead' | 'contact' | 'company' | 'deal' | 'member';
export type CustomFieldType = 'text' | 'number' | 'money' | 'date' | 'select' | 'multiselect' | 'checkbox' | 'url' | 'link';

/** The kinds of record a link field can point at. */
export const LINK_TARGETS: CustomFieldEntity[] = ['lead', 'contact', 'company', 'deal', 'member'];

/** An amount and its currency, as a money field holds it. */
export interface MoneyValue {
  amount: number;
  currency: string;
}

/** Another record, as a link field holds it: its id, and its name when the server could read it. */
export interface LinkValue {
  id: string;
  name?: string | null;
}

export type CustomFieldValue = string | number | boolean | null | string[] | MoneyValue | LinkValue;
export type CustomFieldValues = Record<string, CustomFieldValue>;

/** One family of a select field's options: "Sport & Wellness" with golf, tennis and the rest. */
export interface OptionGroup {
  name: string;
  options: string[];
}

export interface CustomFieldDef {
  id: string;
  entityType: CustomFieldEntity;
  key: string;
  label: string;
  type: CustomFieldType;
  options?: string[] | null;
  /**
   * The families its options are shown in, in order; null when it has none. Each option is in
   * one family at most; the rest are shown after them.
   */
  optionGroups?: OptionGroup[] | null;
  required?: boolean;
  order: number;
  /** What a new record starts with; null for none. */
  defaultValue?: CustomFieldValue;
  /** A money field's currency. */
  currency?: string | null;
  /** The kind of record a link field points at. */
  linkEntityType?: CustomFieldEntity | null;
}

export interface ValuesRow {
  id: string; // `${entityType}:${recordId}`
  entityType: CustomFieldEntity;
  recordId: string;
  values: CustomFieldValues;
}

/** Most records one batch read asks about, as the server takes them. */
export const VALUES_BATCH_SIZE = 500;

/** The sample fields demo mode starts with. Before stores were scoped, real browsers got them too. */
export const DEMO_FIELD_DEFS: readonly CustomFieldDef[] = [
  { id: 'cf-seed-1', entityType: 'contact', key: 'linkedin', label: 'LinkedIn', type: 'url', order: 0 },
  { id: 'cf-seed-2', entityType: 'lead', key: 'budget', label: 'Budget', type: 'number', order: 0 },
  { id: 'cf-seed-3', entityType: 'deal', key: 'source_channel', label: 'Source channel', type: 'select', options: ['Inbound', 'Outbound', 'Referral', 'Event'], order: 0 },
];

const defStore = createMockStore<CustomFieldDef>({
  storageKey: 'crm.mock.customFieldDefs.v1',
  seed: [...DEMO_FIELD_DEFS],
  idOf: (d) => d.id,
});

const valuesStore = createMockStore<ValuesRow>({
  storageKey: 'crm.mock.customFieldValues.v1',
  seed: [],
  idOf: (r) => r.id,
});

function slugify(label: string): string {
  return label.toLowerCase().trim().replace(/[^a-z0-9]+/g, '_').replace(/^_+|_+$/g, '') || 'field';
}

/** Whether a value is no value: nothing, blank text, no options picked. */
export function isEmptyValue(value: CustomFieldValue | undefined): boolean {
  if (value === null || value === undefined) return true;
  if (typeof value === 'string') return value.trim() === '';
  if (Array.isArray(value)) return value.length === 0;
  return false;
}

/** A run of options to show together: a family's, or (named null) the options in no family. */
export interface OptionSection {
  name: string | null;
  options: string[];
}

/**
 * A select field's options as a form shows them: each family that has any, in its order, then
 * the options in no family, under "Other" when there are families. A field without families is
 * one section with no name, as it always looked.
 */
export function optionSections(field: Pick<CustomFieldDef, 'options' | 'optionGroups'>): OptionSection[] {
  const options = field.options ?? [];
  const placed = new Set<string>();
  const sections: OptionSection[] = [];
  for (const group of field.optionGroups ?? []) {
    // In the field's order, each option once, and only options the field still has.
    const inGroup = new Set(group.options);
    const members = options.filter((o) => inGroup.has(o) && !placed.has(o));
    members.forEach((o) => placed.add(o));
    if (members.length > 0) sections.push({ name: group.name, options: members });
  }
  const rest = options.filter((o) => !placed.has(o));
  if (rest.length > 0) sections.push({ name: sections.length > 0 ? 'Other' : null, options: rest });
  return sections;
}

/** A value as one line of text, for a list's cell: "1200.00 CHF", "Golf, Wine", "Yes". */
export function valueText(field: Pick<CustomFieldDef, 'type'>, value: CustomFieldValue | undefined): string {
  if (isEmptyValue(value)) return '';
  if (Array.isArray(value)) return value.join(', ');
  if (typeof value === 'boolean') return value ? 'Yes' : 'No';
  if (typeof value === 'object' && value !== null) {
    if ('amount' in value) return `${Number(value.amount).toFixed(2)} ${value.currency ?? ''}`.trim();
    if ('id' in value) return value.name ?? value.id;
  }
  if (field.type === 'checkbox') return value ? 'Yes' : 'No';
  return String(value);
}

// ---- Definitions ----

export async function getFieldDefinitions(entityType?: CustomFieldEntity, req?: RequestOptions): Promise<CustomFieldDef[]> {
  return apiWithFallback(
    async () => {
      const q = entityType ? `?entityType=${entityType}` : '';
      const res = await authFetchJson<CustomFieldDef[]>(`/api/custom-fields${q}`, req);
      return Array.isArray(res) ? res : [];
    },
    async () => {
      await delay(120);
      return defStore.list().filter((d) => !entityType || d.entityType === entityType).sort((a, b) => a.order - b.order);
    },
  );
}

export interface CustomFieldInput {
  entityType: CustomFieldEntity;
  label: string;
  type: CustomFieldType;
  options?: string[];
  /** Families for the options; null takes them off. Left out on a change, they stay. */
  optionGroups?: OptionGroup[] | null;
  required?: boolean;
  defaultValue?: CustomFieldValue;
  currency?: string | null;
  linkEntityType?: CustomFieldEntity | null;
}

export async function createFieldDefinition(input: CustomFieldInput): Promise<CustomFieldDef | null> {
  return apiWithFallback(
    () => authFetchJson<CustomFieldDef>('/api/custom-fields', { method: 'POST', body: JSON.stringify(input) }),
    async () => {
      await delay(150);
      const existing = defStore.list().filter((d) => d.entityType === input.entityType);
      return defStore.add({
        id: mockId('cf'),
        entityType: input.entityType,
        key: `${slugify(input.label)}_${Math.random().toString(36).slice(2, 6)}`,
        label: input.label,
        type: input.type,
        options: input.options,
        optionGroups: input.optionGroups?.length ? input.optionGroups : null,
        required: input.required,
        defaultValue: input.defaultValue ?? null,
        currency: input.currency ?? null,
        linkEntityType: input.linkEntityType ?? null,
        order: existing.length,
      });
    },
  );
}

/**
 * Change a field: only what is sent changes. A default sent as null is taken off. A field
 * holding values cannot change its kind (the server answers with a conflict).
 */
export async function updateFieldDefinition(id: string, patch: Partial<Omit<CustomFieldInput, 'entityType'>>): Promise<CustomFieldDef | null> {
  return apiWithFallback(
    () => authFetchJson<CustomFieldDef>(`/api/custom-fields/${id}`, { method: 'PUT', body: JSON.stringify(patch) }),
    async () => { await delay(120); return defStore.update(id, patch as Partial<CustomFieldDef>); },
  );
}

// ---- Member interests ----

/** The member interests catalogue a club sets up in one click, as the server makes it (MemberInterests). */
export const MEMBER_INTERESTS: readonly OptionGroup[] = [
  { name: 'Sport & Wellness', options: ['Golf', 'Tennis & padel', 'Horse riding', 'Sailing & boating', 'Skiing & mountain sports', 'Wellness & spa', 'Fitness & personal coaching', 'Cycling'] },
  { name: 'Lifestyle', options: ['Wine', 'Fine dining', 'Cigars & spirits', 'Fine watchmaking', 'Classic & luxury cars', 'Art & collecting', 'Fashion & design'] },
  { name: 'Culture & Travel', options: ['Classical music & opera', 'Luxury travel', 'Hunting & fishing', 'Family activities'] },
  { name: 'Business & Engagement', options: ['Networking & business', 'Investment & wealth management', 'Philanthropy', 'Personal development', 'Talks & conferences'] },
];

/** The key of the interests field, the same on members and leads so a lead's come along when they join. */
export const INTERESTS_KEY = 'interests';

export interface InterestsSetUpField {
  entityType: CustomFieldEntity;
  /** Made now; otherwise it was there and was added to. */
  created: boolean;
  optionsAdded: string[];
  familiesAdded: string[];
  /** Options it had in no family, put in their catalogue family now. */
  optionsGrouped: string[];
  field: CustomFieldDef;
}

export interface InterestsSetUp {
  /** Something was added; false when both fields already had the whole catalogue. */
  changed: boolean;
  /** Members' field, then leads'. */
  fields: InterestsSetUpField[];
}

/** Whether a field already holds the whole catalogue, each option (ignoring case) in a family. */
export function hasInterestsCatalogue(field: CustomFieldDef | undefined): boolean {
  if (!field || field.type !== 'multiselect') return false;
  const grouped = new Set((field.optionGroups ?? []).flatMap((g) => g.options).map((o) => o.toLowerCase()));
  const offered = new Set((field.options ?? []).map((o) => o.toLowerCase()));
  return MEMBER_INTERESTS.every((family) => family.options.every((o) => offered.has(o.toLowerCase()) && grouped.has(o.toLowerCase())));
}

/** What a field becomes with the catalogue added: demo mode's copy of the server's rule (MemberInterests.Merge). */
function mergeInterests(options: string[], groups: OptionGroup[]) {
  const same = (a: string, b: string) => a.toLowerCase() === b.toLowerCase();
  const merged = [...options];
  const optionsAdded: string[] = [];
  for (const option of MEMBER_INTERESTS.flatMap((f) => f.options)) {
    if (!merged.some((m) => same(m, option))) { merged.push(option); optionsAdded.push(option); }
  }
  const families = groups.map((g) => ({ name: g.name, options: [...g.options] }));
  const grouped = new Set(families.flatMap((f) => f.options).map((o) => o.toLowerCase()));
  const familiesAdded: string[] = [];
  const optionsGrouped: string[] = [];
  for (const family of MEMBER_INTERESTS) {
    const spelled = family.options
      .map((o) => merged.find((m) => same(m, o)) ?? o)
      .filter((o) => !grouped.has(o.toLowerCase()));
    if (spelled.length === 0) continue;
    let target = families.find((f) => same(f.name, family.name));
    if (!target) { target = { name: family.name, options: [] }; families.push(target); familiesAdded.push(family.name); }
    target.options.push(...spelled);
    optionsGrouped.push(...spelled.filter((o) => !optionsAdded.includes(o)));
    spelled.forEach((o) => grouped.add(o.toLowerCase()));
  }
  for (const f of families) f.options.sort((a, b) => merged.indexOf(a) - merged.indexOf(b));
  return { options: merged, optionGroups: families, optionsAdded, familiesAdded, optionsGrouped };
}

/**
 * Set up member interests: an "Interests" multiple choice on members and on leads with the club
 * catalogue in four families, or what an existing one lacks. Nothing chosen in it is touched, and
 * doing it again changes nothing.
 */
export async function setUpMemberInterests(): Promise<InterestsSetUp> {
  return apiWithFallback(
    () => authFetchJson<InterestsSetUp>('/api/custom-fields/presets/interests', { method: 'POST' }),
    async () => {
      await delay(150);
      const kinds: CustomFieldEntity[] = ['member', 'lead'];
      const existing = kinds.map((kind) => defStore.list().find((d) => d.entityType === kind && d.key === INTERESTS_KEY));
      // Both are checked before either changes, as the server does.
      const wrong = existing.find((f) => f && f.type !== 'multiselect');
      if (wrong) {
        throw new Error(`The ${wrong.entityType}s already have a field “${wrong.label}” with the key “interests” that is not a multiple choice, so it can't hold the interests. Nothing was changed`);
      }
      const fields: InterestsSetUpField[] = [];
      let changed = false;
      kinds.forEach((entityType, i) => {
        const field = existing[i];
        const merged = mergeInterests(field?.options ?? [], field?.optionGroups ?? []);
        if (field) {
          if (JSON.stringify([field.options, field.optionGroups ?? []]) !== JSON.stringify([merged.options, merged.optionGroups])) changed = true;
          const saved = defStore.update(field.id, { options: merged.options, optionGroups: merged.optionGroups }) ?? field;
          fields.push({ entityType, created: false, optionsAdded: merged.optionsAdded, familiesAdded: merged.familiesAdded, optionsGrouped: merged.optionsGrouped, field: saved });
          return;
        }
        changed = true;
        const made = defStore.add({
          id: mockId('cf'), entityType, key: INTERESTS_KEY, label: 'Interests', type: 'multiselect',
          options: merged.options, optionGroups: merged.optionGroups,
          order: defStore.list().filter((d) => d.entityType === entityType).length,
        });
        fields.push({ entityType, created: true, optionsAdded: [], familiesAdded: [], optionsGrouped: [], field: made });
      });
      return { changed, fields };
    },
  );
}

/** Put one kind of record's fields in this order: every one of them, by id. */
export async function reorderFieldDefinitions(entityType: CustomFieldEntity, ids: string[]): Promise<CustomFieldDef[]> {
  return apiWithFallback(
    async () => {
      const res = await authFetchJson<CustomFieldDef[]>('/api/custom-fields/order', { method: 'PUT', body: JSON.stringify({ entityType, ids }) });
      return Array.isArray(res) ? res : [];
    },
    async () => {
      await delay(80);
      ids.forEach((fieldId, order) => defStore.update(fieldId, { order }));
      return defStore.list().filter((d) => d.entityType === entityType).sort((a, b) => a.order - b.order);
    },
  );
}

export async function deleteFieldDefinition(id: string): Promise<boolean> {
  return apiWithFallback(
    async () => { const res = await authFetch(`/api/custom-fields/${id}`, { method: 'DELETE' }); await ensureOk(res); return true; },
    async () => { await delay(120); return defStore.remove(id); },
  );
}

// ---- Values ----

export async function getFieldValues(entityType: CustomFieldEntity, recordId: string, req?: RequestOptions): Promise<CustomFieldValues> {
  return apiWithFallback(
    async () => {
      const res = await authFetchJson<CustomFieldValues>(`/api/custom-fields/values?entityType=${entityType}&recordId=${recordId}`, req);
      return res ?? {};
    },
    async () => { await delay(80); return valuesStore.byId(`${entityType}:${recordId}`)?.values ?? {}; },
  );
}

/**
 * The values of many records at once, for a list's columns: asked in batches of
 * {@link VALUES_BATCH_SIZE}, as the server takes them. Records the caller cannot see, and
 * records with no values, are not in the answer.
 */
export async function getFieldValuesBatch(entityType: CustomFieldEntity, recordIds: string[], req?: RequestOptions): Promise<Record<string, CustomFieldValues>> {
  const ids = [...new Set(recordIds)];
  if (ids.length === 0) return {};
  return apiWithFallback(
    async () => {
      const result: Record<string, CustomFieldValues> = {};
      for (let i = 0; i < ids.length; i += VALUES_BATCH_SIZE) {
        const slice = ids.slice(i, i + VALUES_BATCH_SIZE);
        const res = await authFetchJson<Record<string, CustomFieldValues>>('/api/custom-fields/values/batch', {
          method: 'POST', body: JSON.stringify({ entityType, recordIds: slice }), signal: req?.signal,
        });
        Object.assign(result, res ?? {});
      }
      return result;
    },
    async () => {
      const result: Record<string, CustomFieldValues> = {};
      for (const id of ids) {
        const row = valuesStore.byId(`${entityType}:${id}`);
        if (row) result[id] = row.values;
      }
      return result;
    },
  );
}

/**
 * Save a record's values. Send only the fields that changed: a field left out keeps its
 * value, so two people editing different fields of one record do not undo each other.
 * Null empties a field.
 */
export async function saveFieldValues(entityType: CustomFieldEntity, recordId: string, values: CustomFieldValues): Promise<boolean> {
  return apiWithFallback(
    async () => { const res = await authFetch('/api/custom-fields/values', { method: 'PUT', body: JSON.stringify({ entityType, recordId, values }) }); await ensureOk(res); return true; },
    async () => {
      await delay(120);
      const id = `${entityType}:${recordId}`;
      const current = valuesStore.byId(id)?.values ?? {};
      const merged: CustomFieldValues = { ...current };
      for (const [key, value] of Object.entries(values)) {
        if (isEmptyValue(value)) delete merged[key];
        else merged[key] = value;
      }
      if (valuesStore.byId(id)) valuesStore.update(id, { values: merged });
      else valuesStore.add({ id, entityType, recordId, values: merged });
      return true;
    },
  );
}

/** A value to compare by. The same choices in another order are the same value: a field has its own order. */
const comparable = (value: CustomFieldValue | undefined) => JSON.stringify(Array.isArray(value) ? [...value].sort() : value);

/** The keys whose value differs between two copies of a record's values, with the new value (null where it was emptied). */
export function changedValues(before: CustomFieldValues, after: CustomFieldValues): CustomFieldValues {
  const changed: CustomFieldValues = {};
  for (const key of new Set([...Object.keys(before), ...Object.keys(after)])) {
    const was = isEmptyValue(before[key]) ? null : before[key];
    const now = isEmptyValue(after[key]) ? null : after[key];
    if (comparable(was) !== comparable(now)) changed[key] = now ?? null;
  }
  return changed;
}
