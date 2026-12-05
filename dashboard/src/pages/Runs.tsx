import { useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import { DatabaseBackups } from '../components/DatabaseBackups';
import { Card } from '../components/Card';
import { QueryState } from '../components/States';
import { formatCount, formatDateTime } from '../lib/format';
import { useRuns } from '../lib/queries';
import type { RunDto } from '../api/types';

function cost(run: RunDto) {
  if (run.inputTokens === 0 && run.outputTokens === 0) return '—';
  return run.estimatedCost == null ? 'n/a' : `${run.estimatedCost.toLocaleString(undefined, { maximumFractionDigits: 4 })} ${run.costCurrency}`;
}

/**
 * Trace id of the run's pipeline.run span (to paste into the Aspire dashboard). The full id is real text: CSS only
 * shortens it visually, and one click selects all of it, so it can be copied by hand when the clipboard is blocked.
 */
function TraceId({ traceId }: { traceId: string | null }) {
  const [state, setState] = useState<'idle' | 'copied' | 'failed'>('idle');
  if (!traceId) return <>—</>;
  const copy = async () => {
    try {
      await navigator.clipboard.writeText(traceId);
      setState('copied');
      window.setTimeout(() => setState('idle'), 2000);
    } catch {
      setState('failed');
    }
  };
  return (
    <span className="trace-id">
      <code title={traceId}>{traceId}</code>
      <button type="button" className="button button-small" onClick={copy} aria-label={state === 'copied' ? 'Copied' : 'Copy trace id'}>
        {state === 'copied' ? 'Copied' : 'Copy'}
      </button>
      {state === 'failed' && (
        <span className="secondary-text" role="status">
          Copy failed: select the id and copy it.
        </span>
      )}
    </span>
  );
}

function EmailRunsPanel() {
  const runs = useRuns();
  return (
    <Card title="Email runs" subtitle="Manual runs, latest first. The next run continues from the last completed one.">
      <p className="hint">
        To see a run step by step, copy its trace id and search it under Traces in the Aspire dashboard (http://localhost:18888 with Docker).
      </p>
      <QueryState query={runs} isEmpty={(rows) => rows.length === 0} empty="No runs yet. Use Run now to process new email.">
        {(rows) => (
          <div className="table-scroll">
            <table className="data-table">
              <thead>
                <tr>
                  <th scope="col">Started</th>
                  <th scope="col">Status</th>
                  <th scope="col">Mailboxes</th>
                  <th scope="col">Emails received</th>
                  <th scope="col" className="num">
                    Processed
                  </th>
                  <th scope="col" className="num">
                    Rules / LLM
                  </th>
                  <th scope="col" className="num">
                    In review
                  </th>
                  <th scope="col" className="num">
                    Tokens in / out
                  </th>
                  <th scope="col" className="num">
                    Est. cost
                  </th>
                  <th scope="col">Triggered by</th>
                  <th scope="col">Trigger source</th>
                  <th scope="col">Trace</th>
                  <th scope="col">Error</th>
                </tr>
              </thead>
              <tbody>
                {rows.map((r) => (
                  <tr key={r.id}>
                    <td className="nowrap">{formatDateTime(r.startedAt)}</td>
                    <td>
                      <span className={`badge badge-run-${r.status.toLowerCase()}`}>{r.status}</span>
                      {r.kind === 'ReprocessReview' && <span className="secondary-text">Reprocess review</span>}
                    </td>
                    <td>
                      {r.accounts.length === 0
                        ? '—'
                        : r.accounts.map((a) => (
                            <span key={a.accountId} className={`secondary-text ${a.status === 'Failed' ? 'error-text' : ''}`}>
                              {a.displayName}: {formatCount(a.emailsProcessed)} {a.status === 'Failed' ? '(failed)' : ''}
                            </span>
                          ))}
                    </td>
                    <td className="nowrap">
                      {r.kind === 'ReprocessReview' ? (
                        'Items waiting for review'
                      ) : (
                        <>
                          {r.processedFrom ? `after ${formatDateTime(r.processedFrom)}` : 'from the start'}
                          {r.processedTo && <span className="secondary-text">up to {formatDateTime(r.processedTo)}</span>}
                        </>
                      )}
                    </td>
                    <td className="num">
                      {formatCount(r.emailsProcessed)} / {formatCount(r.emailsRead)}
                    </td>
                    <td className="num">
                      {formatCount(r.byRules)} / {formatCount(r.byLlm)}
                    </td>
                    <td className="num">{formatCount(r.inReview)}</td>
                    <td className="num nowrap">
                      {formatCount(r.inputTokens)} / {formatCount(r.outputTokens)}
                    </td>
                    <td className="num nowrap">{cost(r)}</td>
                    <td>{r.triggeredBy ?? '—'}</td>
                    <td>{r.triggerSource ?? '—'}</td>
                    <td className="nowrap">
                      <TraceId traceId={r.traceId} />
                    </td>
                    <td className="error-text">{r.errorMessage ?? ''}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </QueryState>
    </Card>
  );
}

function BackupRunsPanel() {
  return (
    <Card title="Backup runs" subtitle="Copies of the whole database, newest first, saved outside Docker. Back up before updating or deleting the volume.">
      <DatabaseBackups />
    </Card>
  );
}

const TABS = [
  ['email-runs', 'Email runs'],
  ['backups', 'Backup runs'],
] as const;

type Tab = (typeof TABS)[number][0];

/** Runs tabs, like Settings; the tab is in the URL (?tab=backups) so it can be linked. */
export function RunsPage() {
  const [params, setParams] = useSearchParams();
  const tab: Tab = TABS.find(([id]) => id === params.get('tab'))?.[0] ?? 'email-runs';
  const show = (next: Tab) =>
    setParams((current) => {
      const updated = new URLSearchParams(current);
      if (next === 'email-runs') updated.delete('tab');
      else updated.set('tab', next);
      return updated;
    });

  return (
    <div className="stack">
      <div className="tabs" role="tablist" aria-label="Runs">
        {TABS.map(([id, label]) => (
          <button key={id} type="button" role="tab" aria-selected={tab === id} className="tab" onClick={() => show(id)}>
            {label}
          </button>
        ))}
      </div>
      {tab === 'backups' ? <BackupRunsPanel /> : <EmailRunsPanel />}
    </div>
  );
}
