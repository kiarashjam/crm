import '@testing-library/jest-dom/vitest';
import { cleanup } from '@testing-library/react';
import { afterEach, beforeAll, afterAll } from 'vitest';
import { server } from './mocks/server';

// The test DOM without the Web Animations API, as it was before happy-dom 21. With
// Element.animate there, motion runs its animations through it, and every one a test leaves
// running is cancelled on unmount with an AbortError nothing awaits: thousands of unhandled
// rejections that say nothing about the app. Without it, motion animates in JavaScript.
// Tests check what is on screen, never the motion.
delete (Element.prototype as { animate?: unknown }).animate;

// Start MSW server before all tests
beforeAll(() => server.listen({ onUnhandledRequest: 'error' }));

// Reset handlers after each test
afterEach(() => {
  cleanup();
  server.resetHandlers();
});

// Close server after all tests
afterAll(() => server.close());
