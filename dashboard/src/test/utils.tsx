import type { ReactElement } from 'react';
import { render } from '@testing-library/react';
import { MemoryRouter, useLocation } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { vi } from 'vitest';
import { RunTrackerProvider } from '../lib/runTracker';

export function LocationProbe() {
  const location = useLocation();
  return <div hidden data-testid="location">{location.search}</div>;
}

export function renderWithProviders(ui: ReactElement, { route = '/' }: { route?: string } = {}) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false, gcTime: 0 }, mutations: { retry: false } } });
  return {
    queryClient,
    ...render(
      <QueryClientProvider client={queryClient}>
        <MemoryRouter initialEntries={[route]}>
          <RunTrackerProvider>
            {ui}
            <LocationProbe />
          </RunTrackerProvider>
        </MemoryRouter>
      </QueryClientProvider>,
    ),
  };
}

export function json(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': status >= 400 ? 'application/problem+json' : 'application/json' } });
}

type Handler = (url: URL, init?: RequestInit) => Response | Promise<Response>;

const category = (id: number, name: string, extractionType: string, patch: Record<string, unknown> = {}) => ({
  id,
  name,
  description: `Fictional ${name} test description.`,
  color: '#2563eb',
  sortOrder: id,
  isActive: true,
  extractionType,
  isSystem: false,
  classificationCount: 0,
  createdAt: '2026-12-01T00:00:00Z',
  updatedAt: '2026-12-01T00:00:00Z',
  ...patch,
});

/** The fictional demo set, as GET /api/categories returns it (Other last). */
export const DEMO_CATEGORIES = [
  category(2, 'Advertising', 'None', { color: '#d97706' }),
  category(3, 'Education', 'None'),
  category(4, 'Purchases', 'Purchase', { color: '#16a34a' }),
  category(5, 'Financial', 'Statement'),
  category(1, 'Other', 'None', { isSystem: true, color: '#6b7280', sortOrder: 9 }),
];

/** Requests every page makes on load (latest run, app settings, categories); a test can override them. */
const DEFAULTS: Record<string, Handler> = {
  'GET /api/categories': () => json(DEMO_CATEGORIES),
  'GET /api/categories/setup': () => json({ required: false, choice: 'Template', canRun: true }),
  'GET /api/review-queue/reasons': () => json([]),
  'GET /api/runs': () => json([]),
  'GET /api/settings': () => json({ timeZone: 'America/Bogota' }),
  'GET /api/accounts': () =>
    json({
      accounts: [
        {
          id: '00000000-0000-0000-0000-00000000de30',
          provider: 'json',
          providerName: 'Demo mailbox',
          displayName: 'Demo mailbox (Json)',
          isDemo: true,
          enabled: true,
          status: 'Ready',
          problem: null,
          connectedAt: null,
          lastSuccessfulReadAt: null,
          expiredAt: null,
        },
      ],
      providers: [{ key: 'gmail', displayName: 'Gmail', configured: true }],
      canRun: true,
      cannotRunReason: null,
    }),
};

/** Replaces fetch with a router of handlers keyed by "METHOD /path". */
export function mockFetch(handlers: Record<string, Handler>) {
  const spy = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = new URL(String(input), 'http://localhost');
    const key = `${init?.method ?? 'GET'} ${url.pathname}`;
    const handler = handlers[key] ?? DEFAULTS[key];
    if (!handler) throw new Error(`Unexpected request ${key}`);
    return handler(url, init);
  });
  vi.stubGlobal('fetch', spy);
  return spy;
}
