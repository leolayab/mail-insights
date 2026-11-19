import { afterEach, describe, expect, it, vi } from 'vitest';
import { screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { AdsBySender } from './Overview';
import { json, mockFetch, renderWithProviders } from '../test/utils';

afterEach(() => vi.unstubAllGlobals());

describe('Ads by sender card', () => {
  it('shows a loading state, then the data as plain text', async () => {
    let resolve: (r: Response) => void = () => {};
    mockFetch({ 'GET /api/runs': () => json([]), 'GET /api/stats/ads-by-sender': () => new Promise<Response>((r) => (resolve = r)) });
    renderWithProviders(<AdsBySender query={{}} />);

    expect(screen.getByRole('status')).toHaveTextContent('Loading');

    resolve(json([{ sender: 'news@promo.example', name: '<img src=x onerror=alert(1)>', count: 3 }]));

    expect(await screen.findByText('<img src=x onerror=alert(1)>')).toBeInTheDocument();
    expect(document.querySelector('img')).toBeNull();
  });

  it('shows an empty state', async () => {
    mockFetch({ 'GET /api/runs': () => json([]), 'GET /api/stats/ads-by-sender': () => json([]) });
    renderWithProviders(<AdsBySender query={{}} />);

    expect(await screen.findByText('No advertising emails for these filters.')).toBeInTheDocument();
  });

  it('shows an error state with retry', async () => {
    let fail = true;
    mockFetch({
      'GET /api/runs': () => json([]),
      'GET /api/stats/ads-by-sender': () =>
        fail ? json({ title: 'Bad request', errors: { sender: ['Must be an email address or a domain.'] } }, 400) : json([{ sender: 'a@b.example', name: 'A', count: 1 }]),
    });
    const user = userEvent.setup();
    renderWithProviders(<AdsBySender query={{ sender: '??' }} />);

    expect(await screen.findByRole('alert')).toHaveTextContent('Must be an email address or a domain.');

    fail = false;
    await user.click(screen.getByRole('button', { name: 'Retry' }));
    expect(await screen.findByText('A')).toBeInTheDocument();
  });
});
