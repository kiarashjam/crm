// A day typed the way the workspace's region writes it. The browser's own date field
// follows the browser: a Swiss club's front desk on an English (US) laptop was offered
// mm/dd/yyyy, and 03/04 meant two different days to the field and to the person.

import { describe, expect, it, vi } from 'vitest';
import { useState } from 'react';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { DateInput, dateOrder, parseDay, writeDay } from './DateInput';

describe('reading a typed day', () => {
  it('reads Swiss dates day first, with a two-digit year in this century', () => {
    expect(parseDay('31.12.2026', 'de-CH')).toBe('2026-12-31');
    expect(parseDay('1.2.26', 'fr-CH')).toBe('2026-02-01');
    expect(parseDay('03.04.2026', 'en-CH')).toBe('2026-04-03');
    expect(parseDay('31122026', 'de-CH')).toBe('2026-12-31');
    expect(parseDay('311226', 'de-CH')).toBe('2026-12-31');
  });

  it('reads ISO in any locale, and month first only where the region writes it so', () => {
    expect(parseDay('2026-12-31', 'de-CH')).toBe('2026-12-31');
    expect(parseDay('12/31/2026', 'en-US')).toBe('2026-12-31');
    expect(parseDay('12/31/2026', 'de-CH')).toBeNull();
  });

  it('refuses what is not a day', () => {
    expect(parseDay('31.02.2026', 'de-CH')).toBeNull();
    expect(parseDay('31.12', 'de-CH')).toBeNull();
    expect(parseDay('soon', 'de-CH')).toBeNull();
    expect(parseDay('', 'de-CH')).toBeNull();
  });

  it('writes a day in the region’s order', () => {
    expect(writeDay('2026-12-31', 'de-CH')).toBe('31.12.2026');
    expect(writeDay('2026-12-31', 'en-US')).toBe('12/31/2026');
    expect(dateOrder('fr-CH').order).toEqual(['day', 'month', 'year']);
  });
});

function Field({ initial = '', onChange }: { initial?: string; onChange: (v: string) => void }) {
  const [value, setValue] = useState(initial);
  return (
    <>
      <label htmlFor="due">Due date</label>
      <DateInput id="due" locale="de-CH" value={value} onChange={(v) => { setValue(v); onChange(v); }} />
    </>
  );
}

describe('the date field', () => {
  it('shows the saved day the Swiss way and hands the page yyyy-mm-dd when one is typed', async () => {
    const onChange = vi.fn();
    const user = userEvent.setup();
    render(<Field initial="2026-12-31" onChange={onChange} />);

    const field = screen.getByLabelText('Due date');
    expect(field).toHaveValue('31.12.2026');
    await user.clear(field);
    expect(onChange).toHaveBeenLastCalledWith('');
    await user.type(field, '03.04.2027');
    expect(onChange).toHaveBeenLastCalledWith('2027-04-03');
    await user.tab();
    expect(field).toHaveValue('03.04.2027');
  });

  it('hands the page no day while what is typed is not one, as the browser’s own field did', async () => {
    const onChange = vi.fn();
    const user = userEvent.setup();
    render(<Field initial="2026-12-31" onChange={onChange} />);

    // Changing the year: on the way from 2026 to 2027 the text reads "31.12.20", a day in
    // 2020. Left at "31.12.202", the page must not keep that day while the field says the
    // text is not a date: a charge saved then would have been due in 2020.
    const field = screen.getByLabelText('Due date');
    await user.clear(field);
    await user.type(field, '31.12.202');
    expect(onChange).toHaveBeenLastCalledWith('');
    await user.tab();
    expect(field).toHaveValue('31.12.202');
    expect(field).toHaveAttribute('aria-invalid', 'true');
    await user.type(field, '7');
    expect(onChange).toHaveBeenLastCalledWith('2027-12-31');
  });

  it('offers a calendar in the region’s language, and writes the day picked the Swiss way', async () => {
    const onChange = vi.fn();
    const user = userEvent.setup();
    render(<Field initial="2026-12-31" onChange={onChange} />);

    await user.click(screen.getByRole('button', { name: 'Pick a date' }));
    // It opens on the saved day's month, weeks starting on Monday, its buttons named in German.
    expect(await screen.findByText('Dezember 2026')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Zum nächsten Monat' })).toBeInTheDocument();
    expect(screen.getAllByRole('columnheader', { hidden: true })[0]).toHaveTextContent('Mo');
    // On the day itself its name begins with "Heute".
    expect(screen.getByRole('button', { name: /^(Heute, )?Donnerstag, 31\. Dezember 2026, ausgewählt$/ })).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Dienstag, 15. Dezember 2026' }));
    expect(onChange).toHaveBeenLastCalledWith('2026-12-15');
    expect(screen.getByLabelText('Due date')).toHaveValue('15.12.2026');
  });

  it('says so when what was typed is not a day, and keeps it to be corrected', async () => {
    const onChange = vi.fn();
    const user = userEvent.setup();
    render(<Field onChange={onChange} />);

    const field = screen.getByLabelText('Due date');
    await user.type(field, '12/31/2026');
    await user.tab();
    expect(field).toHaveValue('12/31/2026');
    expect(field).toHaveAttribute('aria-invalid', 'true');
    expect(screen.getByText('Not a date. Write it as dd.mm.yyyy.')).toBeInTheDocument();
    expect(onChange).not.toHaveBeenCalledWith(expect.stringMatching(/\d{4}-/));
  });
});
