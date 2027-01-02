// CadenceE is free for now, and no end is set (src/app/lib/launchOfferEnd.ts): the site says so
// on any day, in each language, and names no end. What it says around an end is in the tests
// that mock one (launchOffer.test.tsx, freeCrm.test.tsx).
//
// When an end is set, these tests fail on purpose: say the day in the offer's words (docs/SEO.md,
// "The launch offer") and change them here.

import { readdirSync } from 'node:fs';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { de as deTexts } from '@/app/i18n/locales/de';
import { en as enTexts } from '@/app/i18n/locales/en';
import { fr as frTexts } from '@/app/i18n/locales/fr';
import { LAUNCH_OFFER_COPY, LAUNCH_OFFER_ENDS_AT_MS, isLaunchOfferActive } from '@/app/lib/launchOffer';
import { LAUNCH_OFFER_ENDS_AT, LAUNCH_OFFER_LAST_DAY } from '@/app/lib/launchOfferEnd';
import de from './content/de';
import en from './content/en';
import fr from './content/fr';
import type { LanguageContent } from './content/types';
import { CTA_COPY } from './ctaCopy';
import { buildLlmsTxt } from './llms';
import { PAGE_META } from './meta';
import { ogImageSpecs } from './og';
import MarketingPageDe from './pages/MarketingPageDe';
import MarketingPageEn from './pages/MarketingPageEn';
import MarketingPageFr from './pages/MarketingPageFr';
import { MARKETING_PAGES, marketingPath } from './routes';
import { OFFER_OG_PAGES, ROBOTS_INDEX, headForPath } from './seo';
import { sitemapEntries } from './sitemap';
import { SITE_LANGS, type SiteLang } from './site';

const DAYS = ['2027-01-01T00:00:00+01:00', '2027-01-02T12:00:00Z', '2031-07-15T12:00:00Z'];
const CONTENT: Record<SiteLang, LanguageContent> = { en, fr, de };
const PAGE = { en: MarketingPageEn, fr: MarketingPageFr, de: MarketingPageDe };
const APP_TEXTS = { en: enTexts, fr: frTexts, de: deTexts };
const FOR_NOW: Record<SiteLang, RegExp> = { en: /free for now/i, fr: /gratuit pour le moment/i, de: /zurzeit kostenlos/i };

/** A year from the offer's first one on, or "until 31 …": words that would give the offer an end. */
const NAMES_AN_END = /\b20(2[6-9]|[3-9]\d)\b|\b(until|jusqu[’']au|bis( zum)?)\s+\d/i;

/** Every text in a value, whatever its shape. */
function texts(value: unknown): string[] {
  if (typeof value === 'string') return [value];
  return value && typeof value === 'object' ? Object.values(value).flatMap(texts) : [];
}

afterEach(() => {
  vi.useRealTimers();
});

describe('the launch offer, with no end set', () => {
  it('runs on any day', () => {
    expect([LAUNCH_OFFER_LAST_DAY, LAUNCH_OFFER_ENDS_AT]).toEqual([null, null]);
    expect(LAUNCH_OFFER_ENDS_AT_MS).toBe(Infinity);
    for (const day of DAYS) expect(isLaunchOfferActive(new Date(day)), day).toBe(true);
    expect(isLaunchOfferActive()).toBe(true);
    expect(isLaunchOfferActive(new Date('not a date'))).toBe(false);
  });

  it('is "free for now" in every language: the badge, the strip, the phone bar and the sign-up form', () => {
    for (const lang of SITE_LANGS) {
      const { badge, ribbon, strip } = LAUNCH_OFFER_COPY[lang];
      for (const text of [badge, ribbon, CTA_COPY[lang].barNote, APP_TEXTS[lang]['login.offerBadge']]) expect(text).toMatch(FOR_NOW[lang]);
      expect(strip).toMatch(lang === 'de' ? /zurzeit kostenlos/ : FOR_NOW[lang]);
    }
  });

  it('names no end: no year and no "until", in the pages, their titles, the data and llms.txt', () => {
    // The guides are not about the offer, and name years of their own (the QR-bill's rules).
    const pages = MARKETING_PAGES.filter((page) => page.kind !== 'guide');
    for (const lang of SITE_LANGS) {
      const said: Record<string, unknown> = {
        offer: LAUNCH_OFFER_COPY[lang],
        buttons: CTA_COPY[lang],
        content: CONTENT[lang].pages,
        meta: pages.map((page) => PAGE_META[lang][page.id]),
        data: pages.map((page) => headForPath(page.paths[lang], Date.parse(DAYS[1]!)).jsonLd),
        signIn: Object.entries(APP_TEXTS[lang]).filter(([key]) => /^(login|demo)\./.test(key)).map(([, text]) => text),
      };
      for (const [where, value] of Object.entries(said)) {
        for (const text of texts(value)) expect(text, `${lang}, ${where}`).not.toMatch(NAMES_AN_END);
      }
    }
    expect(buildLlmsTxt()).toMatch(/CadenceE is free for now, with no end date set/);
    expect(buildLlmsTxt()).not.toMatch(NAMES_AN_END);
  });

  it('is a schema.org Offer at CHF 0 with no last day', () => {
    for (const lang of SITE_LANGS) {
      const data = JSON.stringify(headForPath(marketingPath('pricing', lang), Date.parse(DAYS[2]!)).jsonLd);
      expect(data).toContain('"@type":"Offer","price":"0","priceCurrency":"CHF"');
      expect(data).not.toContain('priceValidUntil');
    }
  });

  it('keeps the free-CRM page indexed and in the sitemap', () => {
    for (const day of DAYS) {
      const now = Date.parse(day);
      const listed = sitemapEntries(undefined, undefined, now).map((entry) => entry.loc);
      for (const lang of SITE_LANGS) {
        const head = headForPath(marketingPath('free-crm', lang), now);
        expect(head.metas.find((m) => m.name === 'robots')?.content, day).toBe(ROBOTS_INDEX);
        expect(listed).toContain(`https://www.cadencee.ai${marketingPath('free-crm', lang)}`);
      }
    }
  });

  it('has its own pictures for a link, at addresses the dated ones never had', () => {
    for (const lang of SITE_LANGS) {
      for (const id of OFFER_OG_PAGES) {
        const image = headForPath(marketingPath(id, lang), Date.parse(DAYS[1]!)).metas.find((m) => m.property === 'og:image')?.content;
        expect(image).toBe(`https://www.cadencee.ai/og/${id}-${lang}-free-for-now.png`);
      }
    }
    // Each picture a page can name is there, and none is left over.
    expect(readdirSync('public/og').sort()).toEqual(ogImageSpecs().map((spec) => spec.path.replace('/og/', '')).sort());
  });

  it('is what the pricing page says, years from now too, and that a price would be announced well before', () => {
    const H1: Record<SiteLang, string> = { en: 'CadenceE is free for now', fr: 'CadenceE est gratuit pour le moment', de: 'CadenceE ist zurzeit kostenlos' };
    const ANNOUNCED: Record<SiteLang, RegExp> = { en: /announce it well before it applies/, fr: /annoncerons le prix bien avant/, de: /geben wir den Preis lange vorher bekannt/ };
    for (const day of DAYS) {
      for (const lang of SITE_LANGS) {
        vi.useFakeTimers({ toFake: ['Date'] });
        vi.setSystemTime(new Date(day));
        const Page = PAGE[lang];
        const { container, unmount } = render(
          <MemoryRouter initialEntries={[marketingPath('pricing', lang)]}>
            <Page id="pricing" />
          </MemoryRouter>,
        );
        expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent(H1[lang]);
        const main = container.querySelector('main')!.textContent!;
        expect(main).toMatch(ANNOUNCED[lang]);
        expect(main).not.toMatch(NAMES_AN_END);
        expect(main).not.toMatch(/has ended|est terminée|ist beendet/);
        unmount();
      }
    }
  });
});
