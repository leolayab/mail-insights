import { afterEach, describe, expect, it, vi } from 'vitest';
import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { RunsPage } from '../pages/Runs';
import { App } from '../App';
import { json, mockFetch, renderWithProviders } from '../test/utils';
import type { BackupCreatedDto, BackupDto, BackupsDto, RunDto } from '../api/types';

afterEach(() => vi.unstubAllGlobals());

const backup = (patch: Partial<BackupDto> = {}): BackupDto => ({
  fileName: 'mailinsights-backup-2026-12-04_14-35-12.zip',
  kind: 'Manual',
  createdAt: '2026-12-04T19:35:12Z',
  sizeBytes: 1_258_291,
  ...patch,
});

const list = (patch: Partial<BackupsDto> = {}): BackupsDto => ({
  folder: 'C:\\backups',
  retentionDays: 7,
  inProgress: false,
  backups: [],
  lastError: null,
  ...patch,
});

const activeRun: RunDto = {
  id: 'r1',
  kind: 'NewEmails',
  status: 'Running',
  startedAt: '2026-12-04T19:00:00Z',
  finishedAt: null,
  processedFrom: null,
  processedTo: null,
  emailsRead: 3,
  emailsProcessed: 1,
  byRules: 1,
  byLlm: 0,
  inReview: 0,
  inputTokens: 0,
  outputTokens: 0,
  estimatedCost: null,
  costCurrency: 'USD',
  errorMessage: null,
  traceId: null,
  triggerSource: 'Dashboard',
  triggeredBy: 'local-user',
  accounts: [],
};

describe('Runs tabs', () => {
  it('has Email runs (default) and Backup runs, with the tab in the URL', async () => {
    mockFetch({ 'GET /api/backups': () => json(list()) });
    const user = userEvent.setup();
    renderWithProviders(<RunsPage />, { route: '/runs' });

    expect(await screen.findByRole('tab', { name: 'Email runs' })).toHaveAttribute('aria-selected', 'true');
    expect(screen.getByRole('heading', { name: 'Email runs' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Back up now' })).toBeNull();

    await user.click(screen.getByRole('tab', { name: 'Backup runs' }));

    expect(screen.getByRole('tab', { name: 'Backup runs' })).toHaveAttribute('aria-selected', 'true');
    expect(screen.getByRole('heading', { name: 'Backup runs' })).toBeInTheDocument();
    expect(await screen.findByRole('button', { name: 'Back up now' })).toBeInTheDocument();
    expect(screen.getByTestId('location')).toHaveTextContent('?tab=backups');

    await user.click(screen.getByRole('tab', { name: 'Email runs' }));
    expect(screen.getByTestId('location')).toBeEmptyDOMElement();
  });
});

describe('Back up now (Runs › Backup runs)', () => {
  it('shows "No backups yet" and the folder, then backs up and shows what was saved', async () => {
    let backups = list();
    const created: BackupCreatedDto = { backup: backup(), rowCounts: { Emails: 60, Runs: 1, MailAccounts: 2 }, deleted: ['old.zip'] };
    const fetchSpy = mockFetch({
      'GET /api/backups': () => json(backups),
      'POST /api/backups': () => {
        backups = list({ backups: [backup()] });
        return json(created, 201);
      },
    });
    const user = userEvent.setup();
    renderWithProviders(<RunsPage />, { route: '/runs?tab=backups' });

    expect(await screen.findByText('No backups yet')).toBeInTheDocument();
    expect(screen.getByText('C:\\backups')).toBeInTheDocument();
    expect(screen.getByText(/last 7 days are kept/)).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Back up now' }));

    expect(
      await screen.findByText('Saved mailinsights-backup-2026-12-04_14-35-12.zip (1.2 MB): 60 emails, 1 run. 1 backup older than the retention period deleted.'),
    ).toBeInTheDocument();
    expect(await screen.findByTestId('last-backup')).toHaveTextContent(/^Last backup: .+ \(1\.2 MB\)$/);
    const post = fetchSpy.mock.calls.find(([input, init]) => init?.method === 'POST' && String(input).includes('/api/backups'));
    expect(new Headers(post![1]!.headers).get('X-MailInsights-Client')).toBe('dashboard');
  });

  it('lists the backups, newest first, with kind and size', async () => {
    mockFetch({
      'GET /api/backups': () =>
        json(
          list({
            backups: [
              backup(),
              backup({ fileName: 'mailinsights-backup-2026-12-01_09-00-00-premigration.zip', kind: 'PreMigration', createdAt: '2026-12-01T14:00:00Z', sizeBytes: 900 }),
            ],
          }),
        ),
    });
    renderWithProviders(<RunsPage />, { route: '/runs?tab=backups' });

    await screen.findByText('Before migration');
    const rows = screen.getAllByRole('row').filter((r) => within(r).queryByText(/mailinsights-backup-/));
    expect(rows).toHaveLength(2);
    expect(within(rows[0]!).getByText('Manual')).toBeInTheDocument();
    expect(within(rows[1]!).getByText('Before migration')).toBeInTheDocument();
    expect(within(rows[1]!).getByText('900 B')).toBeInTheDocument();
  });

  it('is disabled while a run is active', async () => {
    mockFetch({
      'GET /api/runs': () => json([activeRun]),
      'GET /api/runs/r1': () => json(activeRun),
      'GET /api/backups': () => json(list()),
    });
    renderWithProviders(<RunsPage />, { route: '/runs?tab=backups' });

    expect(await screen.findByText('Available when the run finishes.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Back up now' })).toBeDisabled();
  });

  it('is disabled while another backup is in progress', async () => {
    mockFetch({ 'GET /api/backups': () => json(list({ inProgress: true })) });
    renderWithProviders(<RunsPage />, { route: '/runs?tab=backups' });

    expect(await screen.findByRole('button', { name: 'Backing up…' })).toBeDisabled();
  });

  it('polls while a backup started elsewhere is running, then re-enables the button', async () => {
    let calls = 0;
    mockFetch({ 'GET /api/backups': () => json(list({ inProgress: calls++ === 0 })) });
    renderWithProviders(<RunsPage />, { route: '/runs?tab=backups' });

    expect(await screen.findByRole('button', { name: 'Backing up…' })).toBeDisabled();
    expect(await screen.findByRole('button', { name: 'Back up now' }, { timeout: 5000 })).toBeEnabled();
  }, 10000);

  it('shows why a backup failed, and the last failed attempt', async () => {
    mockFetch({
      'GET /api/backups': () => json(list({ lastError: { message: 'Backup folder /backups cannot be created or is not writable.', at: '2026-12-04T19:00:00Z' } })),
      'POST /api/backups': () =>
        json({ title: 'Backup folder not available', detail: 'Backup folder /backups cannot be created or is not writable.', status: 503 }, 503),
    });
    const user = userEvent.setup();
    renderWithProviders(<RunsPage />, { route: '/runs?tab=backups' });

    expect(await screen.findByText(/Last backup attempt failed/)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Back up now' }));

    expect(await screen.findByText('Backup failed: Backup folder /backups cannot be created or is not writable.')).toBeInTheDocument();
  });

  it.each(['/', '/emails', '/review', '/settings'])('is not on %s, only on Runs › Backup runs', async (route) => {
    // Other pages' data requests fail here (not mocked); that is fine, only the button matters.
    mockFetch({ 'GET /api/backups': () => json(list()) });
    const { unmount } = renderWithProviders(<App />, { route });
    expect(await screen.findByRole('button', { name: 'Run now' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Back up now' })).toBeNull();
    unmount();

    renderWithProviders(<App />, { route: '/runs?tab=backups' });
    expect(await screen.findByRole('button', { name: 'Back up now' })).toBeInTheDocument();
  });
});
