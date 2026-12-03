import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useSearchParams } from 'react-router-dom';
import { request } from '../api/client';
import type { AccountStatus, MailAccountDto, MailProviderDto } from '../api/types';
import { Card } from '../components/Card';
import { QueryState } from '../components/States';
import { formatDateTime } from '../lib/format';
import { useAccounts } from '../lib/queries';
import { CategoriesPanel } from './SettingsCategories';
import { BackupPanel, ThresholdsPanel, TrustedSendersPanel } from './settings/Panels';

/** Messages for the redirect back from the provider (?account=connected|error&reason=...). */
const REASONS: Record<string, string> = {
  not_configured: 'Gmail is not configured: set GOOGLE_CLIENT_ID and GOOGLE_CLIENT_SECRET in .env and recreate the api container.',
  state: 'The connection could not be verified (it expired or was opened in another browser). Try again.',
  denied: 'Access was not granted.',
  code: 'Google did not return an authorization code. Try again.',
  exchange: 'Google refused the authorization code. Try again.',
  scope: 'Google granted more than read-only access, so the connection was discarded. Only gmail.readonly is accepted.',
  no_refresh_token: 'Google did not return a refresh token. Remove MailInsights from your Google account permissions and try again.',
  profile: 'The mailbox address could not be read. Try again.',
};

const STATUS_LABEL: Record<AccountStatus, string> = {
  Ready: 'Connected',
  Disabled: 'Disabled',
  Disconnected: 'Disconnected',
  Expired: 'Expired',
  NotConfigured: 'Not configured',
};

const STATUS_BADGE: Record<AccountStatus, string> = {
  Ready: 'badge-run-completed',
  Disabled: '',
  Disconnected: '',
  Expired: 'badge-run-failed',
  NotConfigured: 'badge-pending',
};

const name = (a: MailAccountDto) => (a.isDemo ? a.displayName : `${a.providerName} ${a.displayName}`);

function Outcome() {
  const [params, setParams] = useSearchParams();
  const outcome = params.get('account');
  if (!outcome) return null;
  const dismiss = () => setParams(new URLSearchParams());
  const ok = outcome === 'connected';
  return (
    <div className={`banner ${ok ? 'banner-ok' : 'banner-error'}`} role={ok ? 'status' : 'alert'}>
      {ok ? 'Mailbox connected (read-only).' : (REASONS[params.get('reason') ?? ''] ?? 'The mailbox could not be connected.')}{' '}
      <button type="button" className="link-button" onClick={dismiss}>
        Dismiss
      </button>
    </div>
  );
}

function ConnectButton({ provider }: { provider: MailProviderDto }) {
  if (!provider.configured) {
    return (
      <p className="hint">
        <strong>{provider.displayName}</strong> is not configured: set GOOGLE_CLIENT_ID and GOOGLE_CLIENT_SECRET in .env (see the README, “Real Gmail”).
      </p>
    );
  }
  // A plain navigation: the API redirects to Google's consent page and back to this page.
  return (
    <a className="button button-primary" href={`/api/accounts/${provider.key}/connect`}>
      Connect {provider.displayName}
    </a>
  );
}

function MailboxesPanel() {
  const accounts = useAccounts();
  const queryClient = useQueryClient();
  const refresh = () => queryClient.invalidateQueries({ queryKey: ['data'] });

  const toggle = useMutation({
    mutationFn: (a: MailAccountDto) => request<MailAccountDto>('PATCH', `/api/accounts/${a.id}`, { body: { enabled: !a.enabled } }),
    onSuccess: refresh,
  });
  const disconnect = useMutation({
    mutationFn: (a: MailAccountDto) => request<MailAccountDto>('POST', `/api/accounts/${a.id}/disconnect`),
    onSuccess: refresh,
  });
  const error = toggle.error ?? disconnect.error;

  return (
    <>
      <Outcome />
      <Card title="Mailboxes" subtitle="Run now reads every enabled mailbox, one after another, each from where its last run stopped.">
        <p className="hint">Read-only: MailInsights never sends, deletes, moves or labels email. Only masked addresses are shown.</p>
        <QueryState query={accounts}>
          {(data) => (
            <>
              <p className="next-run" role="status">
                {data.canRun ? (
                  <>
                    Next run reads:{' '}
                    {data.accounts
                      .filter((a) => a.status === 'Ready')
                      .map(name)
                      .join(', ')}
                  </>
                ) : (
                  <span className="run-failed">Run now is off: {data.cannotRunReason}</span>
                )}
              </p>
              <div className="table-scroll">
                <table className="data-table">
                  <thead>
                    <tr>
                      <th scope="col">Mailbox</th>
                      <th scope="col">Status</th>
                      <th scope="col">Connected</th>
                      <th scope="col">Last successful read</th>
                      <th scope="col">Actions</th>
                    </tr>
                  </thead>
                  <tbody>
                    {data.accounts.map((a) => (
                      <tr key={a.id}>
                        <td>
                          <span className="primary-text">{name(a)}</span>
                          {a.isDemo && <span className="secondary-text">Fake dataset for demos and screenshots</span>}
                        </td>
                        <td>
                          <span className={`badge ${STATUS_BADGE[a.status]}`}>{STATUS_LABEL[a.status]}</span>
                          {a.problem && a.status !== 'Disconnected' && <span className="secondary-text">{a.problem}</span>}
                        </td>
                        <td className="nowrap">{a.isDemo ? '—' : formatDateTime(a.connectedAt)}</td>
                        <td className="nowrap">{a.lastSuccessfulReadAt ? formatDateTime(a.lastSuccessfulReadAt) : 'Never'}</td>
                        <td>
                          <div className="actions">
                            {(a.status === 'Expired' || a.status === 'Disconnected') && (
                              <a className="button button-small button-primary" href={`/api/accounts/${a.provider}/connect`}>
                                Reconnect
                              </a>
                            )}
                            <button type="button" className="button button-small" disabled={toggle.isPending} onClick={() => toggle.mutate(a)}>
                              {a.enabled ? 'Disable' : 'Enable'}
                            </button>
                            {!a.isDemo && a.connectedAt && (
                              <button
                                type="button"
                                className="button button-small button-danger"
                                disabled={disconnect.isPending}
                                onClick={() => disconnect.mutate(a)}
                              >
                                Disconnect
                              </button>
                            )}
                          </div>
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
              {error && (
                <p className="error-text" role="alert">
                  {error instanceof Error ? error.message : 'The change could not be saved.'}
                </p>
              )}
              <div className="connect-row">
                {data.providers.map((p) => (
                  <ConnectButton key={p.key} provider={p} />
                ))}
              </div>
            </>
          )}
        </QueryState>
      </Card>
    </>
  );
}

const TABS = [
  ['mailboxes', 'Mailboxes'],
  ['categories', 'Categories'],
  ['trusted-senders', 'Trusted senders'],
  ['thresholds', 'Thresholds'],
  ['backup', 'Backup'],
] as const;

type Tab = (typeof TABS)[number][0];

/** Settings tabs; the tab is in the URL (?tab=categories) so it can be linked. */
export function SettingsPage() {
  const [params, setParams] = useSearchParams();
  const tab: Tab = TABS.find(([id]) => id === params.get('tab'))?.[0] ?? 'mailboxes';
  const show = (next: Tab) =>
    setParams((current) => {
      const updated = new URLSearchParams(current);
      if (next === 'mailboxes') updated.delete('tab');
      else updated.set('tab', next);
      return updated;
    });

  return (
    <div className="stack">
      <div className="tabs" role="tablist" aria-label="Settings">
        {TABS.map(([id, label]) => (
          <button key={id} type="button" role="tab" aria-selected={tab === id} className="tab" onClick={() => show(id)}>
            {label}
          </button>
        ))}
      </div>
      {tab === 'categories' && <CategoriesPanel />}
      {tab === 'trusted-senders' && <TrustedSendersPanel />}
      {tab === 'thresholds' && <ThresholdsPanel />}
      {tab === 'backup' && <BackupPanel />}
      {tab === 'mailboxes' && <MailboxesPanel />}
    </div>
  );
}
