// A membership ends on a day. By the hour it was marked overdue from the first morning hour of its last day,
// while the renewals page and the morning brief said that it renews today.

import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { renewalOf } from './members';

const on = (day: number, status: 'Active' | 'Lapsed' = 'Active') => ({ renewsAtUtc: new Date(2026, 11, day, 1).toISOString(), status });

describe('renewalOf', () => {
  beforeEach(() => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date(2026, 11, 25, 18));
  });
  afterEach(() => vi.useRealTimers());

  it('is not overdue on its last day, and overdue the day after', () => {
    expect(renewalOf(on(25))).toBe('soon');
    expect(renewalOf(on(24))).toBe('overdue');
  });

  it('says soon for thirty days, and nothing of a membership that is over anyway', () => {
    expect(renewalOf(on(54))).toBe('soon');
    expect(renewalOf(on(56))).toBeNull();
    expect(renewalOf(on(24, 'Lapsed'))).toBeNull();
  });
});
