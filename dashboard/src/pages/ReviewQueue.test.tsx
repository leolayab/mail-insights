import { afterEach, describe, expect, it, vi } from 'vitest';
import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { ReviewQueuePage } from './ReviewQueue';
import { json, mockFetch, renderWithProviders } from '../test/utils';
import type { ReviewItem } from '../api/types';

const item = (patch: Partial<ReviewItem>): ReviewItem => ({
  emailId: 'm1',
  receivedAt: '2026-10-30T15:15:00Z',
  fromName: 'Biblioteca',
  fromAddress: 'biblioteca@u.example',
  subject: 'Préstamo por vencer',
  categoryId: 1,
  source: 'Llm',
  confidence: 0,
  reviewReasons: ['ModelError'],
  purchase: null,
  statement: null,
  reviewStatus: 'Pending',
  version: 3,
  ...patch,
});

const page = (items: ReviewItem[]) => ({ items, page: 1, pageSize: 20, total: items.length });

afterEach(() => vi.unstubAllGlobals());

describe('Review queue', () => {
  it('pending items offer approve, correct and reject', async () => {
    const fetch = mockFetch({ 'GET /api/runs': () => json([]), 'GET /api/review-queue': () => json(page([item({})])) });
    renderWithProviders(<ReviewQueuePage />, { route: '/review' });

    const row = (await screen.findByText('Préstamo por vencer')).closest('li')!;
    for (const name of ['Approve', 'Correct', 'Reject']) expect(within(row).getByRole('button', { name })).toBeInTheDocument();
    const queueCall = fetch.mock.calls.find(([u]) => String(u).startsWith('/api/review-queue'));
    expect(new URL(String(queueCall![0]), 'http://x').searchParams.has('status')).toBe(false);
  });

  it('the rejected view lets you assign the right category', async () => {
    const fetch = mockFetch({
      'GET /api/runs': () => json([]),
      'GET /api/review-queue': (url) =>
        json(page(url.searchParams.get('status') === 'Rejected' ? [item({ reviewStatus: 'Rejected' })] : [])),
      'PATCH /api/review-queue/m1': () => new Response(null, { status: 204 }),
    });
    const user = userEvent.setup();
    renderWithProviders(<ReviewQueuePage />, { route: '/review' });

    await user.click(await screen.findByRole('tab', { name: 'Rejected' }));
    expect(screen.getByTestId('location')).toHaveTextContent('view=rejected');

    const row = (await screen.findByText('Préstamo por vencer')).closest('li')!;
    expect(within(row).queryByRole('button', { name: 'Approve' })).toBeNull();
    expect(within(row).queryByRole('button', { name: 'Reject' })).toBeNull();

    await user.click(within(row).getByRole('button', { name: 'Assign category' }));
    await user.selectOptions(within(row).getByLabelText('Category'), 'Education');
    await user.click(within(row).getByRole('button', { name: 'Assign category' }));

    const patch = fetch.mock.calls.find(([, init]) => init?.method === 'PATCH');
    expect(JSON.parse(String(patch![1]!.body))).toEqual({ action: 'Correct', categoryId: 3, purchase: null, statement: null, version: 3 });
    expect(new Headers(patch![1]!.headers).get('X-MailInsights-Client')).toBe('dashboard');
  });
});

describe('Review queue with user categories', () => {
  it('offers only active categories and shows purchase fields for a Purchase category', async () => {
    mockFetch({
      'GET /api/categories': () =>
        json([
          { id: 4, name: 'Compras', description: 'Receipts and order confirmations.', color: '#16a34a', sortOrder: 0, isActive: true, extractionType: 'Purchase', isSystem: false, classificationCount: 0, createdAt: '2026-12-01T00:00:00Z', updatedAt: '2026-12-01T00:00:00Z' },
          { id: 8, name: 'Old stuff', description: 'Archived category description.', color: '#999999', sortOrder: 1, isActive: false, extractionType: 'None', isSystem: false, classificationCount: 3, createdAt: '2026-12-01T00:00:00Z', updatedAt: '2026-12-01T00:00:00Z' },
          { id: 1, name: 'Other', description: 'Anything else.', color: '#6b7280', sortOrder: 2, isActive: true, extractionType: 'None', isSystem: true, classificationCount: 0, createdAt: '2026-12-01T00:00:00Z', updatedAt: '2026-12-01T00:00:00Z' },
        ]),
      'GET /api/review-queue': () => json(page([item({ reviewReasons: ['CategoryReset', 'CategoryReset:Purchases'] })])),
      'GET /api/review-queue/reasons': () => json([{ reason: 'CategoryReset', count: 1 }, { reason: 'CategoryReset:Purchases', count: 1 }]),
    });
    const user = userEvent.setup();
    renderWithProviders(<ReviewQueuePage />, { route: '/review' });

    expect(await screen.findByText(/were classified before categories became yours/)).toBeInTheDocument();
    const row = (await screen.findByText('Préstamo por vencer')).closest('li')!;
    await user.click(within(row).getByRole('button', { name: 'Correct' }));
    const select = within(row).getByLabelText('Category');
    expect(within(select).queryByRole('option', { name: 'Old stuff' })).toBeNull();
    await user.selectOptions(select, 'Compras');
    expect(within(row).getByLabelText('Merchant')).toBeInTheDocument();
  });

  it('filters the queue by reason through the URL', async () => {
    const fetch = mockFetch({
      'GET /api/review-queue': () => json(page([item({})])),
      'GET /api/review-queue/reasons': () => json([{ reason: 'CategoryReset:Purchases', count: 1 }]),
    });
    const user = userEvent.setup();
    renderWithProviders(<ReviewQueuePage />, { route: '/review' });

    await user.selectOptions(await screen.findByLabelText('Reason'), 'CategoryReset:Purchases');

    expect(screen.getByTestId('location')).toHaveTextContent('reason=CategoryReset%3APurchases');
    await vi.waitFor(() =>
      expect(fetch.mock.calls.some(([u]) => new URL(String(u), 'http://x').searchParams.get('reason') === 'CategoryReset:Purchases')).toBe(true),
    );
  });
});

describe('Rule suggestion after a correction', () => {
  it('is shown even though the corrected row leaves the queue', async () => {
    let corrected = false;
    mockFetch({
      'GET /api/review-queue': () => json(page(corrected ? [] : [item({})])),
      'PATCH /api/review-queue/m1': () => {
        corrected = true;
        return new Response(null, { status: 204 });
      },
      'GET /api/review-queue/m1/rule-suggestion': () => json({ categoryId: 3, type: 'SenderDomain', value: 'u.example', weight: 3 }),
    });
    const user = userEvent.setup();
    renderWithProviders(<ReviewQueuePage />, { route: '/review' });

    const row = (await screen.findByText('Préstamo por vencer')).closest('li')!;
    await user.click(within(row).getByRole('button', { name: 'Correct' }));
    await user.selectOptions(within(row).getByLabelText('Category'), 'Education');
    await user.click(within(row).getByRole('button', { name: 'Save correction' }));

    expect(await screen.findByText(/Always classify sender/)).toHaveTextContent('Always classify sender u.example as Education?');
    expect(screen.queryByText('Préstamo por vencer')).toBeNull();
  });
});

describe('Reprocess with model', () => {
  it('starts a reprocess run, follows it and is disabled while it runs', async () => {
    let started = false;
    const fetch = mockFetch({
      'GET /api/runs': () => json([]),
      'GET /api/review-queue': () => json(page([item({})])),
      'POST /api/runs/reprocess-review': () => {
        started = true;
        return json({ id: 'rp' }, 202);
      },
      'GET /api/runs/rp': () =>
        json({
          id: 'rp', kind: 'ReprocessReview', status: 'Running', startedAt: '2026-11-19T10:00:00Z', finishedAt: null, processedFrom: null,
          processedTo: null, emailsRead: 1, emailsProcessed: 0, byRules: 0, byLlm: 0, inReview: 0, inputTokens: 0, outputTokens: 0,
          estimatedCost: null, costCurrency: 'USD', errorMessage: null,
        }),
    });
    const user = userEvent.setup();
    renderWithProviders(<ReviewQueuePage />, { route: '/review' });

    await user.click(await screen.findByRole('button', { name: 'Reprocess with model' }));

    expect(started).toBe(true);
    await vi.waitFor(() => expect(fetch).toHaveBeenCalledWith('/api/runs/rp', expect.anything()));
    expect(screen.getByRole('button', { name: 'Reprocess with model' })).toBeDisabled();
  });

  it('shows why it cannot start without a model', async () => {
    mockFetch({
      'GET /api/runs': () => json([]),
      'GET /api/review-queue': () => json(page([item({})])),
      'POST /api/runs/reprocess-review': () =>
        json({ title: 'No model configured', detail: 'Reprocessing needs a model: set the Llm__* settings in .env and recreate the api container.' }, 400),
    });
    const user = userEvent.setup();
    const { RunButton } = await import('../components/RunButton');
    renderWithProviders(
      <>
        <RunButton />
        <ReviewQueuePage />
      </>,
      { route: '/review' },
    );

    await user.click(await screen.findByRole('button', { name: 'Reprocess with model' }));

    expect(await screen.findByText(/Reprocessing needs a model/)).toBeInTheDocument();
  });
});

describe('Write requests', () => {
  it('send the client header and the version the reviewer saw', async () => {
    const fetch = mockFetch({
      'GET /api/review-queue': () => json(page([item({ version: 7 })])),
      'PATCH /api/review-queue/m1': () => new Response(null, { status: 204 }),
    });
    const user = userEvent.setup();
    renderWithProviders(<ReviewQueuePage />, { route: '/review' });

    await user.click(await screen.findByRole('button', { name: 'Approve' }));

    const patch = fetch.mock.calls.find(([, init]) => init?.method === 'PATCH');
    expect(JSON.parse(String(patch![1]!.body))).toMatchObject({ action: 'Approve', version: 7 });
    expect(new Headers(patch![1]!.headers).get('X-MailInsights-Client')).toBe('dashboard');
  });

  it('shows the stale-item message on 409', async () => {
    mockFetch({
      'GET /api/review-queue': () => json(page([item({})])),
      'PATCH /api/review-queue/m1': () => json({ title: 'Conflict', detail: 'This item changed since you loaded it. Reload and review it again.' }, 409),
    });
    const user = userEvent.setup();
    renderWithProviders(<ReviewQueuePage />, { route: '/review' });

    await user.click(await screen.findByRole('button', { name: 'Approve' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('This item changed since you loaded it');
  });
});
