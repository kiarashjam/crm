// The welcome email in each language, on the converting side: a handoff takes the email of
// its language, else the default language's, and "an email of this handoff's own" starts
// from that one.
import { describe, expect, it, vi } from 'vitest';
import { useState } from 'react';
import { fireEvent, render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { welcomeEmailFor, welcomeEmails, type OnboardingSettings } from '@/app/api/onboarding';
import { draftFrom, type WelcomeDraft } from './welcome';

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
  it("is the one written in it, else the default language's, else none", () => {
    expect(welcomeEmailFor([french, english], 'en', 'fr')).toEqual(english);
    expect(welcomeEmailFor([french], 'en', 'fr')).toEqual(french);
    expect(welcomeEmailFor([french, { language: 'en', subject: ' ', html: '' }], 'en', 'fr')).toEqual(french);
    expect(welcomeEmailFor([english], 'fr', 'fr')).toBeNull();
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

  it("starts from the default language's when the language chosen has none", () => {
    render(<Fields s={settings([french])} language="en" />);
    expect(screen.getByText('Your welcome template')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('switch', { name: /own HTML/ }));
    expect(screen.getByLabelText('Email HTML')).toHaveValue('<p>Bonjour</p>');
  });
});
