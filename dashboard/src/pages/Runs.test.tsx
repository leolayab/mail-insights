import { afterEach, describe, expect, it, vi } from 'vitest';
import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { RunsPage } from './Runs';
import { json, mockFetch, renderWithProviders } from '../test/utils';
import type { RunDto } from '../api/types';

afterEach(() => vi.unstubAllGlobals());

const TRACE = '4bf92f3577b34da6a3ce929d0e0e4736';

function run(overrides: Partial<RunDto>): RunDto {
  return {
    id: '11111111-1111-1111-1111-111111111111',
    kind: 'NewEmails',
    status: 'Completed',
    startedAt: '2026-09-01T15:00:00Z',
    finishedAt: '2026-09-01T15:00:05Z',
    processedFrom: null,
    processedTo: null,
    emailsRead: 2,
    emailsProcessed: 2,
    byRules: 1,
    byLlm: 1,
    inReview: 0,
    inputTokens: 0,
    outputTokens: 0,
    estimatedCost: null,
    costCurrency: 'USD',
    errorMessage: null,
    traceId: TRACE,
    triggerSource: 'Dashboard',
    triggeredBy: 'local-user',
  accounts: [],
    ...overrides,
  };
}

describe('Runs page', () => {
  it('shows who triggered each run, from where, and its trace id with a hint for the Aspire dashboard', async () => {
    mockFetch({
      'GET /api/runs': () =>
        json([run({}), run({ id: '22222222-2222-2222-2222-222222222222', traceId: null, triggerSource: null, triggeredBy: null })]),
    });
    renderWithProviders(<RunsPage />);

    expect(await screen.findByRole('columnheader', { name: 'Triggered by' })).toBeInTheDocument();
    expect(screen.getByRole('columnheader', { name: 'Trigger source' })).toBeInTheDocument();
    expect(screen.getByRole('columnheader', { name: 'Trace' })).toBeInTheDocument();
    const rows = screen.getAllByRole('row');
    const first = rows[1]!;
    const older = rows[2]!;
    expect(within(first).getByText('local-user')).toBeInTheDocument();
    expect(within(first).getByText('Dashboard')).toBeInTheDocument();
    // The full id is real, selectable text (shortened only visually), so it never depends on the clipboard or a tooltip.
    expect(within(first).getByText(TRACE)).toBeInTheDocument();
    expect(within(older).queryByRole('button', { name: /copy trace id/i })).toBeNull();
    expect(screen.getByText(/Aspire dashboard/)).toBeInTheDocument();
  });

  it('copies the trace id to the clipboard', async () => {
    mockFetch({ 'GET /api/runs': () => json([run({})]) });
    const user = userEvent.setup();
    const writeText = vi.spyOn(navigator.clipboard, 'writeText').mockResolvedValue(undefined);
    renderWithProviders(<RunsPage />);

    await user.click(await screen.findByRole('button', { name: /copy trace id/i }));

    expect(writeText).toHaveBeenCalledWith(TRACE);
    expect(await screen.findByRole('button', { name: /copied/i })).toBeInTheDocument();
  });

  it('tells the user to select the id when the clipboard is not available', async () => {
    mockFetch({ 'GET /api/runs': () => json([run({})]) });
    const user = userEvent.setup();
    vi.spyOn(navigator.clipboard, 'writeText').mockRejectedValue(new Error('denied'));
    renderWithProviders(<RunsPage />);

    await user.click(await screen.findByRole('button', { name: /copy trace id/i }));

    expect(await screen.findByText(/Copy failed/)).toBeInTheDocument();
    expect(screen.getByText(TRACE)).toBeInTheDocument();
  });
});
