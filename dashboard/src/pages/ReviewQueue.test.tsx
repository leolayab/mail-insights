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
  category: 'Other',
  source: 'Llm',
  confidence: 0,
  reviewReasons: ['ModelError'],
  purchase: null,
  statement: null,
  reviewStatus: 'Pending',
  ...patch,
});

const page = (items: ReviewItem[]) => ({ items, page: 1, pageSize: 20, total: items.length });

afterEach(() => vi.unstubAllGlobals());

describe('Review queue', () => {
  it('pending items offer approve, correct and reject', async () => {
    const fetch = mockFetch({ 'GET /api/review-queue': () => json(page([item({})])) });
    renderWithProviders(<ReviewQueuePage />, { route: '/review' });

    const row = (await screen.findByText('Préstamo por vencer')).closest('li')!;
    for (const name of ['Approve', 'Correct', 'Reject']) expect(within(row).getByRole('button', { name })).toBeInTheDocument();
    expect(new URL(String(fetch.mock.calls[0]![0]), 'http://x').searchParams.has('status')).toBe(false);
  });

  it('the rejected view lets you assign the right category', async () => {
    const fetch = mockFetch({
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
    expect(JSON.parse(String(patch![1]!.body))).toEqual({ action: 'Correct', category: 'Education', purchase: null, statement: null });
  });
});
