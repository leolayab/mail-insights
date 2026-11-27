import { afterEach, describe, expect, it, vi } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { SettingsPage } from './Settings';
import { ConnectionBanner } from '../components/ConnectionBanner';
import { RunButton } from '../components/RunButton';
import { json, mockFetch, renderWithProviders } from '../test/utils';
import type { AccountsDto, MailAccountDto } from '../api/types';

const demo: MailAccountDto = {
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
};

const gmail = (patch: Partial<MailAccountDto> = {}): MailAccountDto => ({
  id: '11111111-2222-3333-4444-555555555555',
  provider: 'gmail',
  providerName: 'Gmail',
  displayName: 's***@gmail.com',
  isDemo: false,
  enabled: true,
  status: 'Ready',
  problem: null,
  connectedAt: '2026-11-20T10:00:00Z',
  lastSuccessfulReadAt: '2026-11-21T09:00:00Z',
  expiredAt: null,
  ...patch,
});

const accounts = (patch: Partial<AccountsDto> = {}): AccountsDto => ({
  accounts: [demo, gmail()],
  providers: [{ key: 'gmail', displayName: 'Gmail', configured: true }],
  canRun: true,
  cannotRunReason: null,
  ...patch,
});

const expired = accounts({
  accounts: [{ ...demo, enabled: false, status: 'Disabled' }, gmail({ status: 'Expired', problem: 'Gmail connection expired, reconnect from Settings', expiredAt: '2026-11-21T09:30:00Z' })],
  canRun: false,
  cannotRunReason: 'Gmail connection expired, reconnect from Settings',
});

afterEach(() => vi.unstubAllGlobals());

describe('Settings', () => {
  it('lists the mailboxes with masked addresses, what the next run reads, and a Connect Gmail link', async () => {
    mockFetch({ 'GET /api/accounts': () => json(accounts()) });

    renderWithProviders(<SettingsPage />, { route: '/settings' });

    expect(await screen.findByText('Gmail s***@gmail.com')).toBeInTheDocument();
    expect(screen.getByText(/Next run reads: Demo mailbox \(Json\), Gmail s\*\*\*@gmail.com/)).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Connect Gmail' })).toHaveAttribute('href', '/api/accounts/gmail/connect');
    expect(screen.getAllByText('Connected', { selector: '.badge' })).toHaveLength(2);
  });

  it('disconnects with a POST carrying the client header', async () => {
    const fetch = mockFetch({
      'GET /api/accounts': () => json(accounts()),
      'POST /api/accounts/11111111-2222-3333-4444-555555555555/disconnect': () => json(gmail({ status: 'Disconnected', connectedAt: null, enabled: false })),
    });
    const user = userEvent.setup();
    renderWithProviders(<SettingsPage />, { route: '/settings' });

    await user.click(await screen.findByRole('button', { name: 'Disconnect' }));

    await waitFor(() => expect(fetch.mock.calls.some(([, init]) => init?.method === 'POST')).toBe(true));
    const post = fetch.mock.calls.find(([, init]) => init?.method === 'POST')!;
    expect(new Headers(post[1]!.headers).get('X-MailInsights-Client')).toBe('dashboard');
  });

  it('enables and disables a mailbox with PATCH', async () => {
    const fetch = mockFetch({
      'GET /api/accounts': () => json(accounts()),
      'PATCH /api/accounts/00000000-0000-0000-0000-00000000de30': () => json({ ...demo, enabled: false, status: 'Disabled' }),
    });
    const user = userEvent.setup();
    renderWithProviders(<SettingsPage />, { route: '/settings' });

    const row = (await screen.findByText('Demo mailbox (Json)')).closest('tr')!;
    await user.click(within(row).getByRole('button', { name: 'Disable' }));

    await waitFor(() => expect(fetch.mock.calls.some(([, init]) => init?.method === 'PATCH')).toBe(true));
    const patch = fetch.mock.calls.find(([, init]) => init?.method === 'PATCH')!;
    expect(JSON.parse(String(patch[1]!.body))).toEqual({ enabled: false });
  });

  it('explains why a connection was refused', async () => {
    mockFetch({ 'GET /api/accounts': () => json(accounts()) });

    renderWithProviders(<SettingsPage />, { route: '/settings?account=error&reason=scope' });

    expect(await screen.findByRole('alert')).toHaveTextContent('Only gmail.readonly is accepted');
  });

  it('says how to configure Gmail when the client id is missing', async () => {
    mockFetch({ 'GET /api/accounts': () => json(accounts({ providers: [{ key: 'gmail', displayName: 'Gmail', configured: false }] })) });

    renderWithProviders(<SettingsPage />, { route: '/settings' });

    expect(await screen.findByText(/set GOOGLE_CLIENT_ID and GOOGLE_CLIENT_SECRET in .env/)).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Connect Gmail' })).not.toBeInTheDocument();
  });

  it('offers Reconnect for an expired mailbox', async () => {
    mockFetch({ 'GET /api/accounts': () => json(expired) });

    renderWithProviders(<SettingsPage />, { route: '/settings' });

    expect(await screen.findByRole('link', { name: 'Reconnect' })).toHaveAttribute('href', '/api/accounts/gmail/connect');
    expect(screen.getByText(/Run now is off: Gmail connection expired/)).toBeInTheDocument();
  });
});

describe('Run now and the connection banner', () => {
  it('Run now is disabled with "Connect Gmail in Settings" when no mailbox can be read', async () => {
    mockFetch({
      'GET /api/accounts': () =>
        json(accounts({ accounts: [{ ...demo, enabled: false, status: 'Disabled' }], canRun: false, cannotRunReason: 'Connect Gmail in Settings' })),
    });

    renderWithProviders(<RunButton />);

    await waitFor(() => expect(screen.getByRole('button', { name: 'Run now' })).toBeDisabled());
    expect(screen.getByText(/Connect Gmail in Settings/)).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Open Settings' })).toHaveAttribute('href', '/settings');
  });

  it('keeps showing why Run now is off after a run finished', async () => {
    let readable = true;
    mockFetch({
      'GET /api/accounts': () =>
        json(
          readable
            ? accounts()
            : accounts({ accounts: [{ ...demo, enabled: false, status: 'Disabled' }], canRun: false, cannotRunReason: 'Connect Gmail in Settings' }),
        ),
      'POST /api/runs': () => json({ id: 'r1' }, 202),
      'GET /api/runs/r1': () =>
        json({
          id: 'r1', kind: 'NewEmails', status: 'Completed', startedAt: '2026-11-27T10:00:00Z', finishedAt: '2026-11-27T10:01:00Z',
          processedFrom: null, processedTo: null, emailsRead: 3, emailsProcessed: 3, byRules: 3, byLlm: 0, inReview: 0,
          inputTokens: 0, outputTokens: 0, estimatedCost: null, costCurrency: 'USD', errorMessage: null, traceId: null,
          triggerSource: 'Dashboard', triggeredBy: 'local-user', accounts: [],
        }),
    });
    const user = userEvent.setup();
    const { queryClient } = renderWithProviders(<RunButton />);

    await user.click(await screen.findByRole('button', { name: 'Run now' }));
    expect(await screen.findByText('Done: 3 new emails, 0 sent to review.')).toBeInTheDocument();

    // The last readable mailbox is disabled in Settings.
    readable = false;
    await queryClient.invalidateQueries({ queryKey: ['data'] });

    await waitFor(() => expect(screen.getByRole('button', { name: 'Run now' })).toBeDisabled());
    expect(screen.getByText(/Connect Gmail in Settings/)).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Open Settings' })).toHaveAttribute('href', '/settings');
    expect(screen.getByText('Done: 3 new emails, 0 sent to review.')).toBeInTheDocument();
  });

  it('Run now stays enabled when a mailbox can be read', async () => {
    mockFetch({ 'GET /api/accounts': () => json(accounts()) });

    renderWithProviders(<RunButton />);

    await screen.findByRole('button', { name: 'Run now' });
    await waitFor(() => expect(screen.getByRole('button', { name: 'Run now' })).toBeEnabled());
  });

  it('shows a warning banner when a connection expired', async () => {
    mockFetch({ 'GET /api/accounts': () => json(expired) });

    renderWithProviders(<ConnectionBanner />);

    const banner = await screen.findByRole('alert');
    expect(banner).toHaveTextContent('Connection expired: Gmail s***@gmail.com');
    expect(within(banner).getByRole('link', { name: 'Reconnect in Settings' })).toHaveAttribute('href', '/settings');
  });

  it('shows no banner when every connection works', async () => {
    const fetch = mockFetch({ 'GET /api/accounts': () => json(accounts()) });

    renderWithProviders(<ConnectionBanner />);

    await waitFor(() => expect(fetch).toHaveBeenCalled());
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });
});
