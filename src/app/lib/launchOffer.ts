// The launch offer: CadenceE is free for now, for everyone who signs up, and no end is set.
// Every place the site mentions it (badges, strips, "Start free", the pricing and free-CRM
// pages, meta descriptions, the JSON-LD Offer, the OG images) asks isLaunchOfferActive().
//
// Once an end is set (launchOfferEnd.ts), the promotion disappears by itself from that
// moment on:
//
//   - the prerender runs at deploy time and leaves the offer out once it has ended;
//   - the browser checks again with its own clock when the app starts, so HTML built before
//     the end does not show a stale offer after it (and index.html hides [data-launch-offer]
//     before the first paint, from LAUNCH_OFFER_ENDS_AT_MS injected by vite.config.ts);
//   - the first deploy after the end takes it out of the static HTML too.

import { withFrenchSpacing } from '../marketing/content/typography';
import type { SiteLang } from '../marketing/site';
import { LAUNCH_OFFER_ENDS_AT } from './launchOfferEnd';

/** The first instant after the offer; Infinity while no end is set. */
export const LAUNCH_OFFER_ENDS_AT_MS = LAUNCH_OFFER_ENDS_AT === null ? Infinity : Date.parse(LAUNCH_OFFER_ENDS_AT);

/** True while the offer runs: on any day while no end is set, otherwise until that instant. */
export function isLaunchOfferActive(now: Date | number = Date.now()): boolean {
  const at = typeof now === 'number' ? now : now.getTime();
  return Number.isFinite(at) && at < LAUNCH_OFFER_ENDS_AT_MS;
}

export interface LaunchOfferCopy {
  /** The short badge: "Free for now". */
  badge: string;
  /** The home page hero's ribbon. */
  ribbon: string;
  /** One sentence for the strip. */
  strip: string;
  /** The sign-up button while the offer runs. */
  cta: string;
  /** The header's sign-up button while the offer runs. */
  headerCta: string;
  /** The link from the strip to the pricing page. */
  pricingLink: string;
  /** Said beside a sign-up button. */
  noCard: string;
}

export const LAUNCH_OFFER_COPY: Record<SiteLang, LaunchOfferCopy> = {
  en: {
    badge: 'Free for now',
    ribbon: 'Free for now: sign up and use everything at no cost',
    strip: 'Launch offer: CadenceE is free for now. Sign up and use every feature, with your whole team, at no cost.',
    cta: 'Start free',
    headerCta: 'Start free',
    pricingLink: 'See pricing',
    noCard: 'No credit card required',
  },
  fr: withFrenchSpacing({
    badge: 'Gratuit pour le moment',
    ribbon: 'Gratuit pour le moment : inscrivez-vous et profitez de tout sans frais',
    strip: 'Offre de lancement : CadenceE est gratuit pour le moment. Inscrivez-vous et profitez de toutes les fonctionnalités, avec toute votre équipe, sans frais.',
    cta: 'Commencer gratuitement',
    headerCta: 'Démarrer gratuitement',
    pricingLink: 'Voir les tarifs',
    noCard: 'Sans carte de crédit',
  }),
  de: {
    badge: 'Zurzeit kostenlos',
    ribbon: 'Zurzeit kostenlos: jetzt registrieren und alles ohne Kosten nutzen',
    strip: 'Einführungsangebot: CadenceE ist zurzeit kostenlos. Jetzt registrieren und alle Funktionen mit dem ganzen Team ohne Kosten nutzen.',
    cta: 'Kostenlos starten',
    headerCta: 'Kostenlos starten',
    pricingLink: 'Zu den Preisen',
    noCard: 'Keine Kreditkarte nötig',
  },
};
