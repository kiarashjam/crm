import { describe, expect, it } from 'vitest';
import { landing, pageAskedFor, pageToResume } from './inviteLink';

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

describe('pageAskedFor', () => {
  it('is the page that was opened while signed out, with what was filtered on it', () => {
    expect(pageAskedFor({ from: { pathname: '/leads/abc-123', search: '' } })).toBe('/leads/abc-123');
    expect(pageAskedFor({ from: { pathname: '/deals', search: '?mine=true&overdueOnly=true' } })).toBe('/deals?mine=true&overdueOnly=true');
  });

  it('is nothing for a sign-in that no page asked for, and never leaves the app', () => {
    for (const state of [null, undefined, {}, { from: '/leads' }, { from: { pathname: 7 } }, { from: { pathname: '//evil.example/leads', search: '' } }, { from: { pathname: '/\\evil.example' } }, { from: { pathname: '/login', search: '?mode=register' } }])
      expect(pageAskedFor(state)).toBeNull();
    expect(pageAskedFor({ from: { pathname: '/leads', search: '//evil.example' } })).toBe('/leads');
  });
});

describe('landing', () => {
  it('goes by the workspaces, which lead on to the page', () => {
    expect(landing('/leads?search=Muller')).toEqual({ to: '/organizations', state: { from: '/leads?search=Muller' } });
  });

  it('opens at once what needs no workspace, and a page of the workspace somebody stays in', () => {
    const claude = `/connect-claude/${'x'.repeat(43)}`;
    expect(landing(claude)).toEqual({ to: claude });
    expect(landing('/invites/accept?token=abc')).toEqual({ to: '/invites/accept?token=abc' });
    expect(landing('/invites/accepted')).toEqual({ to: '/organizations', state: { from: '/invites/accepted' } });
    expect(landing('/members', true)).toEqual({ to: '/members' });
    const named = '/leads/abc-123?workspace=0b8f7c1e-3d3f-4c3a-9b0e-2f6a7d1c5e90';
    expect(landing(named)).toEqual({ to: named });
  });

  it('leaves it to the usual landing when no page was asked for, or one outside the app', () => {
    for (const page of [null, undefined, '', '//evil.example', 'https://evil.example/leads', '/login']) expect(landing(page, true)).toBeNull();
  });
});
