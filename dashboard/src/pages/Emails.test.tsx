import { afterEach, describe, expect, it, vi } from 'vitest';
import { screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { EmailsPage } from './Emails';
import { json, mockFetch, renderWithProviders } from '../test/utils';

afterEach(() => vi.unstubAllGlobals());

describe('Emails page', () => {
  const requests = (fetch: ReturnType<typeof mockFetch>) =>
    fetch.mock.calls.map(([u]) => new URL(String(u), 'http://x')).filter((u) => u.pathname === '/api/emails');

  it('filters by category from the card, back to page 1, and lists categories from the API', async () => {
    const fetch = mockFetch({ 'GET /api/emails': () => json({ items: [], page: 1, pageSize: 25, total: 0 }) });
    const user = userEvent.setup();
    renderWithProviders(<EmailsPage />, { route: '/emails?page=3' });

    const picker = await screen.findByLabelText('Category');
    await vi.waitFor(() => expect(screen.getByRole('option', { name: 'Purchases' })).toBeInTheDocument());
    expect(requests(fetch)[0]?.searchParams.has('categoryId')).toBe(false);

    await user.selectOptions(picker, 'Purchases');
    await vi.waitFor(() => {
      const last = requests(fetch).at(-1);
      expect(last?.searchParams.get('categoryId')).toBe('4');
      expect(last?.searchParams.get('page')).toBe('1');
    });

    await user.selectOptions(picker, 'All');
    await vi.waitFor(() => expect(requests(fetch).at(-1)?.searchParams.has('categoryId')).toBe(false));
  });
});
