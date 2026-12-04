import { afterEach, describe, expect, it, vi } from 'vitest';
import { screen } from '@testing-library/react';
import { SettingsNavLink, noMailboxConnected } from './SettingsNavLink';
import { json, mockFetch, renderWithProviders } from '../test/utils';
import type { AccountsDto, MailAccountDto } from '../api/types';

afterEach(() => vi.unstubAllGlobals());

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

const gmail = (status: MailAccountDto['status']): MailAccountDto => ({
  ...demo,
  id: '11111111-1111-1111-1111-111111111111',
  provider: 'gmail',
  providerName: 'Gmail',
  displayName: 'l***@gmail.com',
  isDemo: false,
  status,
});

const dto = (accounts: MailAccountDto[]): AccountsDto => ({ accounts, providers: [], canRun: true, cannotRunReason: null });

describe('Settings link', () => {
  it.each([
    ['only the demo mailbox', [demo], true],
    ['Gmail expired (e.g. after a restore)', [demo, gmail('Expired')], true],
    ['Gmail disconnected', [gmail('Disconnected')], true],
    ['Gmail connected', [demo, gmail('Ready')], false],
    ['Gmail connected but switched off', [gmail('Disabled')], false],
    ['one expired, one connected', [gmail('Expired'), { ...gmail('Ready'), id: '2' }], false],
  ] as const)('%s: red = %s', (_, accounts, red) => {
    expect(noMailboxConnected(dto([...accounts]))).toBe(red);
  });

  it('is red, with a reason for screen readers, when no real mailbox is connected', async () => {
    mockFetch({ 'GET /api/accounts': () => json(dto([demo, gmail('Expired')])) });
    renderWithProviders(<SettingsNavLink />);

    const link = await screen.findByRole('link', { name: /^Settings\s*\(no mailbox connected\)$/ });
    expect(link).toHaveClass('nav-alert');
    expect(link).toHaveAttribute('title', 'No mailbox connected: connect Gmail in Settings');
  });

  it('is normal when Gmail is connected', async () => {
    mockFetch({ 'GET /api/accounts': () => json(dto([demo, gmail('Ready')])) });
    renderWithProviders(<SettingsNavLink />);

    await screen.findByRole('link', { name: 'Settings' });
    await new Promise((r) => setTimeout(r, 50));
    expect(screen.getByRole('link', { name: 'Settings' })).not.toHaveClass('nav-alert');
  });
});
