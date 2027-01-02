import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { LAUNCH_OFFER_ENDS_AT_MS, isLaunchOfferActive } from './launchOffer';
import { LaunchOfferBadge, LaunchOfferStrip } from '@/app/marketing/components/LaunchOffer';
import MarketingPageEn from '@/app/marketing/pages/MarketingPageEn';
import { headForPath } from '@/app/marketing/seo';
import { buildLlmsTxt } from '@/app/marketing/llms';

// The launch offer has no end set; here it gets one, so what the site says on both sides stays checked.
vi.mock('@/app/lib/launchOfferEnd');

describe('isLaunchOfferActive, with an end set', () => {
  it('runs through the last day, 23:59:59 in Zurich', () => {
    expect(isLaunchOfferActive(new Date('2026-11-25T09:00:00+01:00'))).toBe(true);
    expect(isLaunchOfferActive(new Date('2026-12-31T23:59:59+01:00'))).toBe(true);
    expect(isLaunchOfferActive(new Date('2026-12-31T23:59:59.999+01:00'))).toBe(true);
    expect(isLaunchOfferActive(Date.parse('2026-12-31T22:59:59Z'))).toBe(true);
  });

  it('has ended from midnight in Zurich, and stays ended', () => {
    expect(isLaunchOfferActive(new Date('2027-01-01T00:00:00+01:00'))).toBe(false);
    expect(isLaunchOfferActive(Date.parse('2026-12-31T23:00:00Z'))).toBe(false);
    expect(isLaunchOfferActive(new Date('2030-06-01T00:00:00Z'))).toBe(false);
    expect(LAUNCH_OFFER_ENDS_AT_MS).toBe(Date.UTC(2026, 11, 31, 23, 0, 0));
  });

  it('treats an invalid date as no offer', () => {
    expect(isLaunchOfferActive(new Date('not a date'))).toBe(false);
  });
});

describe('the offer on the site, before and after its end', () => {
  afterEach(() => {
    vi.useRealTimers();
  });

  function at(iso: string) {
    vi.useFakeTimers({ toFake: ['Date'] });
    vi.setSystemTime(new Date(iso));
  }

  it('shows the strip and badge before the end, and nothing after', () => {
    at('2026-12-31T22:30:00Z');
    const { unmount } = render(
      <MemoryRouter>
        <LaunchOfferBadge lang="fr" />
        <LaunchOfferStrip lang="en" />
      </MemoryRouter>,
    );
    expect(screen.getByText('Gratuit pour le moment')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: /Start free/ })).toHaveAttribute('data-track', 'cta-signup');
    unmount();

    at('2027-01-01T08:00:00+01:00');
    const after = render(
      <MemoryRouter>
        <LaunchOfferBadge lang="fr" />
        <LaunchOfferStrip lang="en" />
      </MemoryRouter>,
    );
    expect(after.container).toBeEmptyDOMElement();
  });

  it('turns the pricing page into its after-offer version, head included', () => {
    at('2026-12-01T12:00:00Z');
    const during = render(
      <MemoryRouter initialEntries={['/pricing']}>
        <MarketingPageEn id="pricing" />
      </MemoryRouter>,
    );
    expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent('CadenceE is free for now');
    expect(screen.getAllByRole('link', { name: /Start free/ }).length).toBeGreaterThan(0);
    during.unmount();

    at('2027-01-01T00:00:01+01:00');
    render(
      <MemoryRouter initialEntries={['/pricing']}>
        <MarketingPageEn id="pricing" />
      </MemoryRouter>,
    );
    expect(screen.getByRole('heading', { level: 1 })).toHaveTextContent('CadenceE pricing for clubs and sales teams');
    expect(document.body.textContent).not.toMatch(/free for now|Start free/i);
    expect(screen.getAllByRole('link', { name: /Create your workspace/ })[0]).toHaveAttribute('data-track', 'cta-signup');

    const head = headForPath('/pricing', Date.now());
    expect(head.title).toBe('CadenceE Pricing for Clubs and Sales Teams');
    expect(head.metas.find((m) => m.property === 'og:image')?.content).toBe('https://www.cadencee.ai/og/pricing-en.png');
  });

  it('uses the offer OG image for home and pricing only while it runs', () => {
    const og = (path: string, now: number) => headForPath(path, now).metas.find((m) => m.property === 'og:image')?.content;
    const during = Date.parse('2026-11-25T12:00:00Z');
    const after = Date.parse('2027-02-01T12:00:00Z');
    expect(og('/', during)).toBe('https://www.cadencee.ai/og/home-en-free-for-now.png');
    expect(og('/de/preise', during)).toBe('https://www.cadencee.ai/og/pricing-de-free-for-now.png');
    expect(og('/sales-crm', during)).toBe('https://www.cadencee.ai/og/sales-en.png');
    expect(og('/', after)).toBe('https://www.cadencee.ai/og/home-en.png');
  });

  it('mentions the offer in llms.txt only while it runs', () => {
    expect(buildLlmsTxt(Date.parse('2026-11-25T12:00:00Z'))).toMatch(/CadenceE is free for now/);
    expect(buildLlmsTxt(Date.parse('2027-01-05T12:00:00Z'))).not.toMatch(/free for now|launch offer/i);
  });
});
