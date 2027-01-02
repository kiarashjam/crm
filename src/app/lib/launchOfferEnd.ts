// When the launch offer ends. No end is set: CadenceE is free for now.
//
// To end it, set both below and say the day in the offer's words: docs/SEO.md, "The launch
// offer", lists where they are.

/** The last day of the offer, such as '2027-06-30' (schema.org priceValidUntil); null while no end is set. */
export const LAUNCH_OFFER_LAST_DAY = null as string | null;

/** The first instant after it, midnight in Zurich, such as '2027-07-01T00:00:00+02:00'; null while no end is set. */
export const LAUNCH_OFFER_ENDS_AT = null as string | null;
