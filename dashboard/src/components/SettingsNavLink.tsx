import { NavLink } from 'react-router-dom';
import type { AccountsDto } from '../api/types';
import { useAccounts } from '../lib/queries';

/**
 * True when no real mailbox is connected: no Gmail (or other provider) account, or every one is expired or
 * disconnected (for example after a restore, which never includes the connection keys). The demo mailbox does not
 * count. A connected account that is switched off still counts as connected.
 */
export function noMailboxConnected(accounts: AccountsDto): boolean {
  return !accounts.accounts.some((a) => !a.isDemo && (a.status === 'Ready' || a.status === 'Disabled'));
}

/** "Settings" in the main navigation; red while no real mailbox is connected. */
export function SettingsNavLink() {
  const accounts = useAccounts();
  const alert = accounts.data !== undefined && noMailboxConnected(accounts.data);
  return (
    <NavLink
      to="/settings"
      className={({ isActive }) => [isActive ? 'active' : '', alert ? 'nav-alert' : ''].filter(Boolean).join(' ') || undefined}
      title={alert ? 'No mailbox connected: connect Gmail in Settings' : undefined}
    >
      Settings
      {alert && <span className="visually-hidden"> (no mailbox connected)</span>}
    </NavLink>
  );
}
