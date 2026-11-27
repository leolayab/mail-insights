import { Link, useLocation } from 'react-router-dom';
import { useAccounts } from '../lib/queries';

/** Warning across the app when a mailbox's connection expired (the last run that read it failed for that reason). */
export function ConnectionBanner() {
  const accounts = useAccounts();
  const { pathname } = useLocation();
  const expired = (accounts.data?.accounts ?? []).filter((a) => a.status === 'Expired');
  if (expired.length === 0) return null;
  const names = expired.map((a) => `${a.providerName} ${a.displayName}`).join(', ');
  return (
    <div className="banner banner-warning" role="alert">
      <strong>Connection expired:</strong> {names}. The last run could not read {expired.length === 1 ? 'it' : 'them'}.{' '}
      {pathname === '/settings' ? 'Reconnect below.' : <Link to="/settings">Reconnect in Settings</Link>}
    </div>
  );
}
