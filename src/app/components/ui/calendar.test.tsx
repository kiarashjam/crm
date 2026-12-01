// The shared calendar behind every date field's picker. It wraps react-day-picker, whose
// markup and class names changed between majors; these tests hold what people use it for:
// a month to read, a day to pick with the mouse or the keyboard, days that can't be picked,
// and a selected day that stands out.

import { describe, expect, it, vi } from 'vitest';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { fr } from 'react-day-picker/locale/fr';
import { Calendar } from './calendar';

// A fixed month and "today", so the tests don't depend on the day they run.
const december = new Date(2026, 11, 1);

describe('Calendar', () => {
  it('shows a month: its name, the weekdays and its days', () => {
    render(<Calendar mode="single" defaultMonth={december} today={december} weekStartsOn={1} />);

    expect(screen.getByText('December 2026')).toBeInTheDocument();
    const grid = screen.getByRole('grid');
    // The weekday row is hidden from screen readers: each day's button already says its weekday.
    const weekdays = within(grid).getAllByRole('columnheader', { hidden: true });
    expect(weekdays.map((h) => h.textContent)).toEqual(['Mo', 'Tu', 'We', 'Th', 'Fr', 'Sa', 'Su']);
    expect(screen.getByRole('button', { name: 'Thursday, December 31st, 2026' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Today, Tuesday, December 1st, 2026' })).toBeInTheDocument();
  });

  it('hands the page the day clicked', async () => {
    const onSelect = vi.fn();
    const user = userEvent.setup();
    render(<Calendar mode="single" defaultMonth={december} today={december} onSelect={onSelect} />);

    await user.click(screen.getByRole('button', { name: 'Tuesday, December 15th, 2026' }));

    expect(onSelect).toHaveBeenCalledTimes(1);
    const day = onSelect.mock.calls[0]?.[0] as Date;
    expect([day.getFullYear(), day.getMonth(), day.getDate()]).toEqual([2026, 11, 15]);
  });

  it('marks the selected day, and keeps the dark fill it had with v8', () => {
    render(<Calendar mode="single" defaultMonth={december} today={december} selected={new Date(2026, 11, 15)} onSelect={() => {}} />);

    const selected = screen.getByRole('button', { name: 'Tuesday, December 15th, 2026, selected' });
    expect(selected.closest('td')).toHaveAttribute('aria-selected', 'true');
    expect(selected).toHaveClass('bg-primary', 'text-primary-foreground');
    expect(screen.getByRole('button', { name: /^Today, / })).toHaveClass('bg-accent');
  });

  it('does not let a disabled day be picked', async () => {
    const onSelect = vi.fn();
    const user = userEvent.setup();
    render(
      <Calendar
        mode="single"
        defaultMonth={december}
        today={december}
        disabled={{ before: new Date(2026, 11, 10) }}
        onSelect={onSelect}
      />,
    );

    const early = screen.getByRole('button', { name: 'Saturday, December 5th, 2026' });
    expect(early).toBeDisabled();
    await user.click(early);
    expect(onSelect).not.toHaveBeenCalled();

    await user.click(screen.getByRole('button', { name: 'Thursday, December 10th, 2026' }));
    expect(onSelect).toHaveBeenCalledTimes(1);
  });

  it('can be used with the keyboard: arrows move between days, Enter picks one', async () => {
    const onSelect = vi.fn();
    const user = userEvent.setup();
    render(<Calendar mode="single" defaultMonth={december} today={december} selected={new Date(2026, 11, 15)} onSelect={onSelect} />);

    // The selected day is the one stop in the tab order; the arrows go from there.
    const selected = screen.getByRole('button', { name: /December 15th, 2026, selected/ });
    expect(selected).toHaveAttribute('tabindex', '0');
    selected.focus();
    await user.keyboard('{ArrowRight}');
    expect(document.activeElement).toHaveAccessibleName('Wednesday, December 16th, 2026');
    await user.keyboard('{ArrowDown}');
    expect(document.activeElement).toHaveAccessibleName('Wednesday, December 23rd, 2026');
    await user.keyboard('{Enter}');

    const day = onSelect.mock.calls[0]?.[0] as Date;
    expect([day.getMonth(), day.getDate()]).toEqual([11, 23]);
  });

  it('turns the month with its arrows, named in the calendar’s language', async () => {
    const user = userEvent.setup();
    render(<Calendar mode="single" defaultMonth={december} today={december} locale={fr} />);

    expect(screen.getByText('décembre 2026')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Aller au mois suivant' }));
    expect(screen.getByText('janvier 2027')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Aller au mois précédent' }));
    expect(screen.getByText('décembre 2026')).toBeInTheDocument();
  });
});
