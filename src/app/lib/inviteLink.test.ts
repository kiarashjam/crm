import { describe, expect, it } from 'vitest';
import { pageToResume } from './inviteLink';

describe('pageToResume', () => {
  it('returns to the invitation link, token and all, after signing in', () => {
    const state = { from: { pathname: '/invites/accept', search: '?token=abc_123-x' } };
    expect(pageToResume(state)).toBe('/invites/accept?token=abc_123-x');
  });

  it('returns to the page that lets Claude in, with its challenge or without', () => {
    const page = `/connect-claude/${'aB3_-'.repeat(8)}xyz`;
    expect(pageToResume({ from: { pathname: page, search: '?next=//evil.example' } })).toBe(page);
    expect(pageToResume({ from: { pathname: '/connect-claude', search: '' } })).toBe('/connect-claude');
  });

  it('leaves every other page to the usual landing', () => {
    expect(pageToResume({ from: { pathname: '/leads', search: '' } })).toBeNull();
    expect(pageToResume({ from: '/invites/accept?token=x' })).toBeNull();
    expect(pageToResume(null)).toBeNull();
    expect(pageToResume(undefined)).toBeNull();
  });

  it('cannot be pointed out of the app', () => {
    expect(pageToResume({ from: { pathname: '//evil.example/invites/accept', search: '' } })).toBeNull();
    const challenge = 'x'.repeat(43);
    for (const pathname of [
      `//evil.example/connect-claude/${challenge}`, `/connect-claude/${challenge}/more`, `/connect-claude/${challenge}x`,
      `/connect-claude/..${'%2f'.repeat(13)}xx`, '/connect-claude//evil.example', '/connect-claude/',
    ]) expect(pageToResume({ from: { pathname, search: '' } })).toBeNull();
    expect(pageToResume({ from: { pathname: '/invites/accept', search: '//evil.example' } }))
      .toBe('/invites/accept');
  });
});
