import { afterEach, describe, expect, it, vi } from 'vitest';
import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { SummaryCards, TopMerchants, TopSenders } from './Overview';
import { json, mockFetch, renderWithProviders } from '../test/utils';

afterEach(() => vi.unstubAllGlobals());

describe('Top senders card', () => {
  it('shows a loading state, then the data as plain text', async () => {
    let resolve: (r: Response) => void = () => {};
    mockFetch({ 'GET /api/stats/top-senders': () => new Promise<Response>((r) => (resolve = r)) });
    renderWithProviders(<TopSenders query={{}} />);

    expect(await screen.findByRole('status')).toHaveTextContent('Loading');

    resolve(json([{ sender: 'news@promo.example', name: '<img src=x onerror=alert(1)>', count: 3 }]));

    expect(await screen.findByText('<img src=x onerror=alert(1)>')).toBeInTheDocument();
    expect(document.querySelector('img')).toBeNull();
  });

  it('asks for the first active category that is not Other, and the picker changes it', async () => {
    const fetch = mockFetch({ 'GET /api/stats/top-senders': () => json([]) });
    const user = userEvent.setup();
    renderWithProviders(<TopSenders query={{}} />);

    expect(await screen.findByText('No trusted emails in this category for these filters.')).toBeInTheDocument();
    const ids = () => fetch.mock.calls.map(([u]) => new URL(String(u), 'http://x')).filter((u) => u.pathname === '/api/stats/top-senders').map((u) => u.searchParams.get('categoryId'));
    expect(ids()).toContain('2');

    await user.selectOptions(screen.getByLabelText('Category'), 'Education');
    await vi.waitFor(() => expect(ids()).toContain('3'));
  });

  it('shows an error state with retry', async () => {
    let fail = true;
    mockFetch({
      'GET /api/stats/top-senders': () =>
        fail ? json({ title: 'Bad request', errors: { sender: ['Must be an email address or a domain.'] } }, 400) : json([{ sender: 'a@b.example', name: 'A', count: 1 }]),
    });
    const user = userEvent.setup();
    renderWithProviders(<TopSenders query={{ sender: '??' }} />);

    expect(await screen.findByRole('alert')).toHaveTextContent('Must be an email address or a domain.');

    fail = false;
    await user.click(screen.getByRole('button', { name: 'Retry' }));
    expect(await screen.findByText('A')).toBeInTheDocument();
  });
});

describe('Top merchants card', () => {
  const merchants = Array.from({ length: 12 }, (_, i) => ({ merchant: `Shop ${String(i + 1).padStart(2, '0')}`, currency: 'COP', amountMinor: (100 - i) * 100, count: 1 }));
  const calls = (fetch: ReturnType<typeof mockFetch>) =>
    fetch.mock.calls.map(([u]) => new URL(String(u), 'http://x')).filter((u) => u.pathname === '/api/stats/top-merchants');

  it('draws the top 5 bars and pages the table through every merchant', async () => {
    const fetch = mockFetch({ 'GET /api/stats/top-merchants': () => json(merchants) });
    const user = userEvent.setup();
    renderWithProviders(<TopMerchants query={{}} />);

    const bars = await screen.findByRole('list');
    expect(within(bars).getAllByRole('listitem')).toHaveLength(5);
    expect(calls(fetch).every((u) => !u.searchParams.has('limit'))).toBe(true);

    await user.click(screen.getByRole('button', { name: 'Show as table' }));
    const table = screen.getByRole('table');
    expect(within(table).getAllByRole('row')).toHaveLength(1 + 5);
    expect(screen.getByText(/Page 1 of 3/)).toHaveTextContent('12 total');

    await user.click(screen.getByRole('button', { name: 'Next' }));
    expect(within(screen.getByRole('table')).getByText('Shop 06')).toBeInTheDocument();

    await user.selectOptions(screen.getByLabelText('Rows'), '20');
    expect(within(screen.getByRole('table')).getAllByRole('row')).toHaveLength(1 + 12);
    expect(screen.getByText(/Page 1 of 1/)).toBeInTheDocument();
  });

  it('offers only purchase categories and filters by the pick', async () => {
    const fetch = mockFetch({ 'GET /api/stats/top-merchants': () => json(merchants) });
    const user = userEvent.setup();
    renderWithProviders(<TopMerchants query={{}} />);

    const picker = await screen.findByLabelText('Category');
    await vi.waitFor(() => expect(within(picker).getAllByRole('option').map((o) => o.textContent)).toEqual(['All purchase categories', 'Purchases']));
    expect(calls(fetch)[0]?.searchParams.has('categoryId')).toBe(false);

    await user.selectOptions(picker, 'Purchases');
    await vi.waitFor(() => expect(calls(fetch).map((u) => u.searchParams.get('categoryId'))).toContain('4'));
  });
});

describe('Summary', () => {
  it('names categories from the API, never from a list in the code', async () => {
    mockFetch({
      'GET /api/categories': () =>
        json([
          { id: 7, name: 'Bills', description: 'Utility bills and receipts.', color: '#123456', sortOrder: 0, isActive: true, extractionType: 'None', isSystem: false, classificationCount: 2, createdAt: '2026-12-01T00:00:00Z', updatedAt: '2026-12-01T00:00:00Z' },
          { id: 1, name: 'Other', description: 'Anything else.', color: '#6b7280', sortOrder: 1, isActive: true, extractionType: 'None', isSystem: true, classificationCount: 0, createdAt: '2026-12-01T00:00:00Z', updatedAt: '2026-12-01T00:00:00Z' },
        ]),
      'GET /api/stats/summary': () =>
        json({
          totalEmails: 2, trustedEmails: 2, inReview: 0, rejected: 0, byRulesPercent: 50, byLlmPercent: 50, inReviewPercent: 0,
          categories: [{ categoryId: 7, count: 2 }, { categoryId: 1, count: 0 }], totals: [],
        }),
    });
    renderWithProviders(<SummaryCards query={{}} />);

    const list = await screen.findByRole('list', { name: 'Trusted emails per category' });
    expect(list).toHaveTextContent('Bills');
    expect(list).toHaveTextContent('Other');
    expect(list).not.toHaveTextContent('Advertising');
  });
});
