// Families for a dropdown's or multiple choice's options: named sections ("Sport & Wellness",
// "Lifestyle") that the record form and the list filters show the options under. Each option
// gets a family from a plain dropdown beside it; no dragging.

import { ArrowDown, ArrowUp, Plus, Trash2 } from 'lucide-react';
import { Button } from '@/app/components/ui/button';
import { Input } from '@/app/components/ui/input';
import type { OptionGroup } from '@/app/api';

/** A family as it is being arranged: a key of its own, so its name can be blank or change meanwhile. */
export interface FamilyDraft {
  key: string;
  name: string;
  options: string[];
}

let nextKey = 0;
const newKey = () => `family-${(nextKey += 1)}`;

/** The field's families, ready to arrange. */
export function draftsOf(groups: OptionGroup[] | null | undefined): FamilyDraft[] {
  return (groups ?? []).map((g) => ({ key: newKey(), name: g.name, options: [...g.options] }));
}

/**
 * The families to save, each with the options the field still has, in the field's order; or what
 * to put right first, as the server would refuse it.
 */
export function groupsOf(drafts: FamilyDraft[], options: string[]): { groups: OptionGroup[]; problem?: undefined } | { problem: string } {
  const seen = new Set<string>();
  const groups: OptionGroup[] = [];
  for (const draft of drafts) {
    const name = draft.name.trim();
    if (!name) return { problem: 'Give each family a name, or remove the ones you do not need' };
    if (name.length > 60) return { problem: 'A family name is 60 characters at most' };
    if (seen.has(name.toLowerCase())) return { problem: `Two families are called “${name}”; give each its own name` };
    seen.add(name.toLowerCase());
    groups.push({ name, options: options.filter((o) => draft.options.includes(o)) });
  }
  if (groups.length > 20) return { problem: 'A field can have at most 20 families' };
  return { groups };
}

const selectClass = 'h-8 max-w-[11rem] rounded-md border border-slate-200 bg-white px-2 text-xs text-slate-700 disabled:opacity-50';
const iconButton = 'rounded p-1.5 text-slate-500 hover:bg-slate-100 disabled:opacity-30';

export function OptionFamiliesEditor({ options, families, onChange, disabled = false }: {
  /** The field's options as they stand in the form, in order. */
  options: string[];
  families: FamilyDraft[];
  onChange: (next: FamilyDraft[]) => void;
  disabled?: boolean;
}) {
  const label = (family: FamilyDraft, index: number) => family.name.trim() || `Family ${index + 1}`;
  const familyOf = (option: string) => families.find((f) => f.options.includes(option))?.key ?? '';

  const moveOption = (option: string, toKey: string) => onChange(families.map((f) => ({
    ...f,
    options: f.key === toKey ? [...f.options.filter((o) => o !== option), option] : f.options.filter((o) => o !== option),
  })));
  const rename = (key: string, name: string) => onChange(families.map((f) => (f.key === key ? { ...f, name } : f)));
  // Its options go back to no family; nothing chosen on any record changes.
  const remove = (key: string) => onChange(families.filter((f) => f.key !== key));
  const shift = (index: number, by: -1 | 1) => {
    const next = [...families];
    const [moved] = next.splice(index, 1);
    if (!moved) return;
    next.splice(index + by, 0, moved);
    onChange(next);
  };
  const add = () => onChange([...families, { key: newKey(), name: '', options: [] }]);

  const row = (option: string) => (
    <li key={option} className="flex items-center justify-between gap-2 py-1">
      <span className="min-w-0 truncate text-sm text-slate-700">{option}</span>
      <select
        aria-label={`Family of ${option}`}
        className={selectClass}
        value={familyOf(option)}
        disabled={disabled}
        onChange={(e) => moveOption(option, e.target.value)}
      >
        <option value="">No family</option>
        {families.map((f, i) => <option key={f.key} value={f.key}>{label(f, i)}</option>)}
      </select>
    </li>
  );

  const ungrouped = options.filter((o) => !familyOf(o));

  return (
    // min-w-0: in the form's grid, a long option and its dropdown would otherwise widen the whole form on a phone.
    <div className="min-w-0 rounded-xl border border-slate-200 bg-slate-50/60 p-3 sm:col-span-2" role="group" aria-label="Families">
      <div className="flex flex-wrap items-start justify-between gap-2">
        <div className="min-w-0">
          <p className="text-sm font-medium text-slate-700">Families <span className="font-normal text-slate-400">(optional)</span></p>
          <p className="text-xs text-slate-500">Show the options under headings, such as Sport or Lifestyle. Choose a family for each option.</p>
        </div>
        <Button type="button" variant="outline" size="sm" className="h-8 gap-1 bg-white" onClick={add} disabled={disabled}>
          <Plus className="h-3.5 w-3.5" aria-hidden /> Add a family
        </Button>
      </div>

      {families.map((family, i) => {
        const members = options.filter((o) => family.options.includes(o));
        return (
          <section key={family.key} className="mt-3 rounded-lg border border-slate-200 bg-white p-2.5" aria-label={label(family, i)}>
            <div className="flex items-center gap-1">
              <Input
                aria-label={`Name of family ${i + 1}`}
                value={family.name}
                maxLength={60}
                placeholder="Family name, e.g. Sport & Wellness"
                disabled={disabled}
                onChange={(e) => rename(family.key, e.target.value)}
                className="h-8 min-w-0 text-sm font-medium"
              />
              <button type="button" className={iconButton} onClick={() => shift(i, -1)} disabled={disabled || i === 0} aria-label={`Move ${label(family, i)} up`}>
                <ArrowUp className="h-4 w-4" aria-hidden />
              </button>
              <button type="button" className={iconButton} onClick={() => shift(i, 1)} disabled={disabled || i === families.length - 1} aria-label={`Move ${label(family, i)} down`}>
                <ArrowDown className="h-4 w-4" aria-hidden />
              </button>
              <button type="button" className={`${iconButton} hover:bg-red-50 hover:text-red-600`} onClick={() => remove(family.key)} disabled={disabled} aria-label={`Remove the family ${label(family, i)}`}>
                <Trash2 className="h-4 w-4" aria-hidden />
              </button>
            </div>
            {members.length === 0 ? (
              <p className="mt-2 text-xs text-slate-500">No options yet. Pick this family beside an option to move it here.</p>
            ) : (
              <ul className="mt-1 divide-y divide-slate-50">{members.map(row)}</ul>
            )}
          </section>
        );
      })}

      {families.length > 0 && ungrouped.length > 0 && (
        <section className="mt-3" aria-label="Not in a family">
          <p className="text-[11px] font-semibold uppercase tracking-wide text-slate-500">Not in a family (shown under Other)</p>
          <ul className="mt-1 divide-y divide-slate-100">{ungrouped.map(row)}</ul>
        </section>
      )}
    </div>
  );
}
