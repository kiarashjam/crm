// The workspace's saved invitation: read and written on the server, never in this browser.
import { afterEach, describe, expect, it, vi } from 'vitest';

afterEach(() => {
  vi.unstubAllEnvs();
  vi.unstubAllGlobals();
  vi.resetModules();
  localStorage.clear();
});

async function live(response: Response) {
  vi.stubEnv('VITE_API_URL', 'https://api.example.test');
  const fetch = vi.fn().mockResolvedValue(response);
  vi.stubGlobal('fetch', fetch);
  const api = await import('./leadNewsletter');
  return { ...api, fetch };
}

const LETTER = JSON.stringify({ v: 2, images: {}, fr: { subject: 'Bonjour' }, en: { subject: 'Hello' } });

describe('the saved invitation against the live API', () => {
  it('reads the one the workspace saved', async () => {
    const kept = { letter: LETTER, updatedAtUtc: '2026-12-16T10:00:00Z' };
    const { getNewsletterLetter, fetch } = await live(new Response(JSON.stringify(kept), { status: 200 }));

    await expect(getNewsletterLetter()).resolves.toEqual(kept);
    const [url, init] = fetch.mock.calls[0]!;
    expect(url).toBe('https://api.example.test/api/leads/newsletter/letter');
    expect(init.method ?? 'GET').toBe('GET');
  });

  it('answers with no letter when none was saved', async () => {
    const { getNewsletterLetter } = await live(new Response(JSON.stringify({ letter: null, updatedAtUtc: null }), { status: 200 }));

    await expect(getNewsletterLetter()).resolves.toEqual({ letter: null, updatedAtUtc: null });
  });

  it('fails on a server that keeps none yet, for the dialog to carry on without', async () => {
    const { getNewsletterLetter } = await live(new Response(null, { status: 404, statusText: 'Not Found' }));

    await expect(getNewsletterLetter()).rejects.toMatchObject({ status: 404, hasBody: false });
  });

  it('saves the letter as text, in a PUT, and answers with what is kept', async () => {
    const kept = { letter: LETTER, updatedAtUtc: '2026-12-16T10:00:00Z' };
    const { saveNewsletterLetter, fetch } = await live(new Response(JSON.stringify(kept), { status: 200 }));

    await expect(saveNewsletterLetter(LETTER)).resolves.toEqual(kept);
    const [url, init] = fetch.mock.calls[0]!;
    expect(url).toBe('https://api.example.test/api/leads/newsletter/letter');
    expect(init.method).toBe('PUT');
    // The letter goes as a string the server keeps as it is, not as an object for it to read.
    expect(JSON.parse(init.body)).toEqual({ letter: LETTER });
  });

  it('forgets it when given none', async () => {
    const { saveNewsletterLetter, fetch } = await live(new Response(JSON.stringify({ letter: null, updatedAtUtc: null }), { status: 200 }));

    await expect(saveNewsletterLetter(null)).resolves.toEqual({ letter: null, updatedAtUtc: null });
    expect(JSON.parse(fetch.mock.calls[0]![1].body)).toEqual({ letter: null });
  });

  it("keeps the server's reason and code when it refuses a letter", async () => {
    const problem = { title: 'Bad Request', status: 400, detail: 'The letter is too long to keep.', errorCode: 'Newsletter.Letter' };
    const { saveNewsletterLetter, NEWSLETTER_LETTER_MAX } = await live(new Response(JSON.stringify(problem), { status: 400 }));

    await expect(saveNewsletterLetter('x'.repeat(NEWSLETTER_LETTER_MAX + 1))).rejects.toMatchObject({
      message: 'The letter is too long to keep.',
      status: 400,
      code: 'Newsletter.Letter',
    });
    expect(NEWSLETTER_LETTER_MAX).toBe(60_000);
  });
});

describe('the saved invitation in demo mode', () => {
  it('is neither read nor saved: there is no server to keep it, and this browser is not one', async () => {
    vi.stubEnv('VITE_API_URL', '');
    const fetch = vi.fn();
    vi.stubGlobal('fetch', fetch);
    const { getNewsletterLetter, saveNewsletterLetter, NewsletterNeedsServerError } = await import('./leadNewsletter');

    await expect(getNewsletterLetter()).rejects.toBeInstanceOf(NewsletterNeedsServerError);
    await expect(saveNewsletterLetter(LETTER)).rejects.toBeInstanceOf(NewsletterNeedsServerError);
    expect(fetch).not.toHaveBeenCalled();
    expect(JSON.stringify(localStorage)).not.toContain('Bonjour');
  });
});
