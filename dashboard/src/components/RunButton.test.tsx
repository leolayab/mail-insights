import { afterEach, describe, expect, it, vi } from 'vitest';
import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { RunButton } from './RunButton';
import { json, mockFetch, renderWithProviders } from '../test/utils';
import type { RunDto } from '../api/types';

const run = (patch: Partial<RunDto>): RunDto => ({
  id: 'r1',
  kind: 'NewEmails',
  status: 'Running',
  startedAt: '2026-11-19T10:00:00Z',
  finishedAt: null,
  processedFrom: null,
  processedTo: null,
  emailsRead: 10,
  emailsProcessed: 4,
  byRules: 3,
  byLlm: 1,
  inReview: 1,
  inputTokens: 0,
  outputTokens: 0,
  estimatedCost: null,
  costCurrency: 'USD',
  errorMessage: null,
  traceId: null,
  triggerSource: 'Dashboard',
  triggeredBy: 'local-user',
  accounts: [],
  ...patch,
});

afterEach(() => vi.unstubAllGlobals());

describe('Run now', () => {
  it('is disabled while the run is active and shows progress, then the summary', async () => {
    let status: RunDto = run({});
    const fetchSpy = mockFetch({
      'GET /api/runs': () => json([]),
      'POST /api/runs': () => json({ id: 'r1' }, 202),
      'GET /api/runs/r1': () => json(status),
    });
    const user = userEvent.setup();
    const { queryClient } = renderWithProviders(<RunButton />);
    const invalidate = vi.spyOn(queryClient, 'invalidateQueries');

    await user.click(screen.getByRole('button', { name: 'Run now' }));

    const post = fetchSpy.mock.calls.find(([, init]) => init?.method === 'POST');
    expect(new Headers(post![1]!.headers).get('X-MailInsights-Client')).toBe('dashboard');
    expect(await screen.findByText(/4 of 10 emails/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Running…' })).toBeDisabled();

    status = run({ status: 'Completed', emailsProcessed: 10, inReview: 2 });
    await queryClient.refetchQueries({ queryKey: ['run', 'r1'] });

    expect(await screen.findByText('Done: 10 new emails, 2 sent to review.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Run now' })).toBeEnabled();
    expect(invalidate).toHaveBeenCalledWith({ queryKey: ['data'] });
  });

  it('on 409 follows the run that is already active', async () => {
    const fetch = mockFetch({
      'GET /api/runs': () => json([]),
      'POST /api/runs': () => json({ activeRunId: 'other', message: 'busy' }, 409),
      'GET /api/runs/other': () => json(run({ id: 'other', emailsProcessed: 7, emailsRead: 9 })),
    });
    const user = userEvent.setup();
    renderWithProviders(<RunButton />);

    await user.click(screen.getByRole('button', { name: 'Run now' }));

    expect(await screen.findByText(/7 of 9 emails/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Running…' })).toBeDisabled();
    expect(fetch).toHaveBeenCalledWith('/api/runs/other', expect.anything());
  });

  it('is disabled on load when a run is already running', async () => {
    mockFetch({
      'GET /api/runs': () => json([run({ id: 'r9' })]),
      'GET /api/runs/r9': () => json(run({ id: 'r9' })),
    });
    renderWithProviders(<RunButton />);

    await waitFor(() => expect(screen.getByRole('button', { name: 'Running…' })).toBeDisabled());
  });

  it('shows the error of a failed run', async () => {
    mockFetch({
      'GET /api/runs': () => json([]),
      'POST /api/runs': () => json({ id: 'r1' }, 202),
      'GET /api/runs/r1': () => json(run({ status: 'Failed', errorMessage: 'IOException: mailbox unavailable' })),
    });
    const user = userEvent.setup();
    renderWithProviders(<RunButton />);

    await user.click(screen.getByRole('button', { name: 'Run now' }));

    expect(await screen.findByText('Run failed: IOException: mailbox unavailable')).toBeInTheDocument();
  });
});

describe('Run now during a backup', () => {
  it('shows the backup message instead of following a run', async () => {
    mockFetch({
      'GET /api/runs': () => json([]),
      'POST /api/runs': () =>
        json({ title: 'Backup in progress', detail: 'A backup is in progress; start the run when it finishes.', status: 409 }, 409),
    });
    const user = userEvent.setup();
    renderWithProviders(<RunButton />);

    await user.click(screen.getByRole('button', { name: 'Run now' }));

    expect(await screen.findByText('A backup is in progress; start the run when it finishes.')).toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole('button', { name: 'Run now' })).toBeEnabled());
  });
});
