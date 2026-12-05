import { useMutation, useQueryClient } from '@tanstack/react-query';
import { request } from '../api/client';
import type { BackupCreatedDto, BackupDto } from '../api/types';
import { formatBytes, formatCount, formatDateTime } from '../lib/format';
import { useBackups } from '../lib/queries';
import { useRunTracker } from '../lib/runTracker';

const kindLabel = (backup: BackupDto) => (backup.kind === 'PreMigration' ? 'Before migration' : 'Manual');

const plural = (n: number, word: string) => `${formatCount(n)} ${word}${n === 1 ? '' : 's'}`;

function summary(created: BackupCreatedDto): string {
  const counts = created.rowCounts;
  const parts = [plural(counts.Emails ?? 0, 'email'), plural(counts.Runs ?? 0, 'run')];
  const deleted = created.deleted.length > 0 ? ` ${plural(created.deleted.length, 'backup')} older than the retention period deleted.` : '';
  return `Saved ${created.backup.fileName} (${formatBytes(created.backup.sizeBytes)}): ${parts.join(', ')}.${deleted}`;
}

/**
 * Backup runs tab of the Runs page: Back up now and the backups in the folder (database, outside Docker). Not the
 * configuration export in Settings › Backup. Disabled while a run is active (the API refuses with 409 anyway) and while a
 * backup is in progress. Restore is not in the UI: it needs the API stopped (see the README).
 */
export function DatabaseBackups() {
  const backups = useBackups();
  const tracker = useRunTracker();
  const queryClient = useQueryClient();
  const mutation = useMutation({
    mutationFn: () => request<BackupCreatedDto>('POST', '/api/backups'),
    onSettled: () => queryClient.invalidateQueries({ queryKey: ['data', 'backups'] }),
  });

  const data = backups.data;
  const latest = data?.backups[0];
  const busy = mutation.isPending || data?.inProgress === true;
  const disabled = busy || tracker.active;

  return (
    <div className="backup-panel">
      <div className="reprocess">
        <button type="button" className="button button-small" onClick={() => mutation.mutate()} disabled={disabled} aria-busy={busy}>
          {busy ? 'Backing up…' : 'Back up now'}
        </button>
        <span className="secondary-text" data-testid="last-backup">
          {latest ? `Last backup: ${formatDateTime(latest.createdAt)} (${formatBytes(latest.sizeBytes)})` : data ? 'No backups yet' : ''}
        </span>
        {tracker.active && <span className="secondary-text">Available when the run finishes.</span>}
      </div>
      {data && (
        <p className="hint">
          Saved to <code>{data.folder}</code> (outside Docker). Backups from the last {data.retentionDays} days are kept. Mailbox connections are never
          saved in backups: reconnect each mailbox in Settings after a restore.
        </p>
      )}
      <div role="status" aria-live="polite">
        {mutation.isSuccess && <p className="run-done">{summary(mutation.data)}</p>}
        {mutation.isError && <p className="run-failed">Backup failed: {mutation.error.message}</p>}
        {!mutation.isPending && !mutation.isError && data?.lastError && (
          <p className="run-failed">
            Last backup attempt failed ({formatDateTime(data.lastError.at)}): {data.lastError.message}
          </p>
        )}
      </div>
      {data && data.backups.length > 0 && (
        <div className="backup-list">
          <div className="table-scroll">
            <table className="data-table">
              <thead>
                <tr>
                  <th scope="col">Created</th>
                  <th scope="col">Kind</th>
                  <th scope="col" className="num">
                    Size
                  </th>
                  <th scope="col">File</th>
                </tr>
              </thead>
              <tbody>
                {data.backups.map((b) => (
                  <tr key={b.fileName}>
                    <td className="nowrap">{formatDateTime(b.createdAt)}</td>
                    <td>{kindLabel(b)}</td>
                    <td className="num nowrap">{formatBytes(b.sizeBytes)}</td>
                    <td>
                      <code>{b.fileName}</code>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      )}
    </div>
  );
}
