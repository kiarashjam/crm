// The welcome email in each language, on the converting side: a handoff takes the email of
// its language, never another language's. Someone who chose English is not sent the French
// letter: with none in English, the team is told and chooses. "An email of this handoff's own"
// starts from the one in the language chosen, and follows the language while untouched.
import { describe, expect, it, vi } from 'vitest';
import { useState } from 'react';
import { fireEvent, render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { welcomeEmailFor, welcomeEmailMissing, welcomeEmails, type OnboardingSettings } from '@/app/api/onboarding';
import { draftFrom, welcomeLanguageProblem, type WelcomeDraft } from './welcome';

vi.mock('@/app/hooks/useMotionPreference', () => ({ useMotionPreference: () => true }));

const { WelcomeFields } = await import('./WelcomeFields');

const french = { language: 'fr' as const, subject: 'Bienvenue {{firstName}}', html: '<p>Bonjour</p>' };
const english = { language: 'en' as const, subject: 'Welcome {{firstName}}', html: '<p>Hello</p>' };

const settings = (emails: OnboardingSettings['emails']): OnboardingSettings => ({
  hasSecret: true, enabled: true, defaultLanguage: 'fr', addToClubMembers: false, configured: true,
  emailSubject: emails?.find((e) => e.language === 'fr')?.subject, emailHtml: emails?.find((e) => e.language === 'fr')?.html,
  emails, cadenceFields: [], receiverFields: [],
});

describe('the welcome email for a language', () => {
  it('is the one written in it, never another language’s', () => {
    expect(welcomeEmailFor([french, english], 'en')).toEqual(english);
    expect(welcomeEmailFor([french], 'en')).toBeNull();
    expect(welcomeEmailFor([french, { language: 'en', subject: ' ', html: '' }], 'en')).toBeNull();
    expect(welcomeEmailFor([english], 'fr')).toBeNull();
  });

  it('is missing when only another language has one, and says which it can go in instead', () => {
    expect(welcomeEmailMissing([french], 'en', 'fr')).toEqual({ missing: 'en', instead: 'fr' });
    expect(welcomeEmailMissing([english], 'fr', 'fr')).toEqual({ missing: 'fr', instead: 'en' });
    expect(welcomeEmailMissing([french, english], 'en', 'fr')).toBeNull();
    // None written at all: the portal's own design, in any language.
    expect(welcomeEmailMissing([], 'en', 'fr')).toBeNull();
  });

  it('is no problem for a welcome with an email of its own', () => {
    const s = settings([french]);
    const draft = { ...draftFrom(s, 'en') };
    expect(draft.language).toBe('en');
    expect(welcomeLanguageProblem(draft, s)).toEqual({ missing: 'en', instead: 'fr' });
    expect(welcomeLanguageProblem({ ...draft, customEmail: true, emailHtml: '<p>Hi Anna</p>' }, s)).toBeNull();
  });

  it("reads a server from before languages' one email as the default language's", () => {
    const old = { ...settings(undefined), emailSubject: 'Hi', emailHtml: '<p>Hi</p>' };
    expect(welcomeEmails(old)).toEqual([{ language: 'fr', subject: 'Hi', html: '<p>Hi</p>' }]);
    expect(welcomeEmails({ ...old, emailSubject: null, emailHtml: null })).toEqual([]);
  });
});

function Fields({ s, language }: { s: OnboardingSettings; language: WelcomeDraft['language'] }) {
  const [draft, setDraft] = useState<WelcomeDraft>({ ...draftFrom(s), language });
  return <MemoryRouter><WelcomeFields draft={draft} onChange={setDraft} settings={s} showToggle={false} /></MemoryRouter>;
}

describe('an email of this handoff’s own', () => {
  it('starts from the email in the language chosen', () => {
    render(<Fields s={settings([french, english])} language="en" />);
    fireEvent.click(screen.getByRole('switch', { name: /own HTML/ }));
    expect(screen.getByLabelText('Email subject')).toHaveValue('Welcome {{firstName}}');
    expect(screen.getByLabelText('Email HTML')).toHaveValue('<p>Hello</p>');
  });

  it('follows the language while untouched', () => {
    render(<Fields s={settings([french, english])} language="fr" />);
    fireEvent.click(screen.getByRole('switch', { name: /own HTML/ }));
    expect(screen.getByLabelText('Email HTML')).toHaveValue('<p>Bonjour</p>');
    fireEvent.click(screen.getByRole('radio', { name: 'English' }));
    expect(screen.getByLabelText('Email subject')).toHaveValue('Welcome {{firstName}}');
    expect(screen.getByLabelText('Email HTML')).toHaveValue('<p>Hello</p>');
  });
});

describe('a language with no welcome email of its own', () => {
  it('says so, and offers the other language or writing it, never sending the French letter by itself', () => {
    render(<Fields s={settings([french])} language="en" />);
    expect(screen.getByRole('alert')).toHaveTextContent('There is no English welcome email yet, so this welcome cannot go in English.');
    expect(screen.getByText('No English welcome email yet')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Write the English email' })).toHaveAttribute('href', '/settings?tab=welcome');

    fireEvent.click(screen.getByRole('button', { name: 'Send it in French' }));
    expect(screen.getByRole('radio', { name: 'Français' })).toHaveAttribute('aria-checked', 'true');
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(screen.getByText('Your welcome template')).toBeInTheDocument();
  });
});
