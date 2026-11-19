import { Card } from '../components/Card';
import { QueryState } from '../components/States';
import { formatCount, formatDateTime } from '../lib/format';
import { useRuns } from '../lib/queries';
import type { RunDto } from '../api/types';

function cost(run: RunDto) {
  if (run.inputTokens === 0 && run.outputTokens === 0) return '—';
  return run.estimatedCost == null ? 'n/a' : `${run.estimatedCost.toLocaleString(undefined, { maximumFractionDigits: 4 })} ${run.costCurrency}`;
}

export function RunsPage() {
  const runs = useRuns();
  return (
    <Card title="Runs" subtitle="Manual runs, latest first. The next run continues from the last completed one.">
      <QueryState query={runs} isEmpty={(rows) => rows.length === 0} empty="No runs yet. Use Run now to process new email.">
        {(rows) => (
          <div className="table-scroll">
            <table className="data-table">
              <thead>
                <tr>
                  <th scope="col">Started</th>
                  <th scope="col">Status</th>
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
