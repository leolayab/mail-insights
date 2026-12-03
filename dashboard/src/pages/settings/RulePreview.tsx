import { useState } from 'react';
import { useMutation } from '@tanstack/react-query';
import { request } from '../../api/client';
import type { RulePreviewDto } from '../../api/types';
import { Card } from '../../components/Card';
import { CategoryBadge, useCategoryLookup } from '../../lib/categories';
import { formatDateTime, formatPercent } from '../../lib/format';
import { errorText } from './write';

type Show = 'all' | 'rules' | 'changed';

/** "Test rules": the current rules over the latest run's emails, read again (no AI call, nothing saved). */
export function RulePreviewCard() {
  const lookup = useCategoryLookup();
  const [show, setShow] = useState<Show>('all');
  const preview = useMutation({ mutationFn: () => request<RulePreviewDto>('POST', '/api/rules/preview') });
  const data = preview.data;
  const items = (data?.items ?? []).filter((i) => show === 'all' || (show === 'rules' ? i.rulesCategoryId != null : i.changed));

  return (
    <Card title="Test rules" subtitle="Runs your current rules over up to 50 emails of the latest run, read again from the mailbox. No AI call, nothing is saved.">
      <div className="actions">
        <button type="button" className="button button-primary" disabled={preview.isPending} onClick={() => preview.mutate()} aria-busy={preview.isPending}>
          {preview.isPending ? 'Testing…' : 'Test rules'}
        </button>
        {data && (
          <span className="secondary-text" role="status">
            {data.runId === null
              ? 'No completed run yet: use Run now first.'
              : `${data.items.length} emails tested, ${data.items.filter((i) => i.rulesCategoryId != null).length} decided by rules, ${data.items.filter((i) => i.changed).length} changed${data.skipped > 0 ? `, ${data.skipped} could not be read again` : ''}.`}
          </span>
        )}
      </div>
      {preview.isError && (
        <p className="error-text" role="alert">
          {errorText(preview.error, 'Could not test the rules.')}
        </p>
      )}
      {data && data.items.length > 0 && (
        <>
          <div className="tabs" role="tablist" aria-label="Preview filter">
            {(
              [
                ['all', 'All'],
                ['rules', 'Decided by rules'],
                ['changed', 'Changed since last time'],
              ] as const
            ).map(([id, label]) => (
              <button key={id} type="button" role="tab" aria-selected={show === id} className="tab" onClick={() => setShow(id)}>
                {label}
              </button>
            ))}
          </div>
          <div className="table-scroll">
            <table className="data-table">
              <thead>
                <tr>
                  <th scope="col">Received</th>
                  <th scope="col">Sender</th>
                  <th scope="col">Subject</th>
                  <th scope="col">Rules now</th>
                  <th scope="col">Last time</th>
                </tr>
              </thead>
              <tbody>
                {items.map((i) => (
                  <tr key={i.emailId} className={i.changed ? 'changed' : undefined}>
                    <td className="nowrap">{formatDateTime(i.receivedAt)}</td>
                    <td>{i.fromAddress}</td>
                    <td className="subject">{i.subject}</td>
                    <td>
                      {i.rulesCategoryId != null ? <CategoryBadge id={i.rulesCategoryId} lookup={lookup} /> : <span className="secondary-text">AI decides</span>}
                      <span className="secondary-text">
                        {' '}
                        · {formatPercent(i.confidence * 100)}
                        {i.matchedRuleIds.length > 0 && ` · rules ${i.matchedRuleIds.join(', ')}`}
                        {i.suspicious && ' · suspicious sender'}
                      </span>
                    </td>
                    <td>
                      <CategoryBadge id={i.previousCategoryId} lookup={lookup} />
                      <span className="secondary-text"> via {i.previousSource === 'Llm' ? 'AI' : 'rules'}</span>
                      {i.changed && <span className="badge badge-pending">changed</span>}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </>
      )}
    </Card>
  );
}
