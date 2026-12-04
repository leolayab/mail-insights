import { useSearchParams } from 'react-router-dom';
import { Card } from '../components/Card';
import { Pager } from '../components/Pager';
import { QueryState } from '../components/States';
import { REVIEW_STATUSES } from '../api/types';
import { CategoryBadge, useCategoryLookup } from '../lib/categories';
import { useFilters, usePage } from '../lib/filters';
import { formatDateTime, formatMoney, reviewStatusLabel } from '../lib/format';
import { useEmails } from '../lib/queries';

const PAGE_SIZE = 25;

export function EmailsPage() {
  const { query, filters, update } = useFilters();
  const [page, setPage] = usePage();
  const categories = useCategoryLookup();
  const [params, setParams] = useSearchParams();
  const reviewStatus = REVIEW_STATUSES.find((s) => s === params.get('reviewStatus'));
  const emails = useEmails({ ...query, reviewStatus, page, pageSize: PAGE_SIZE });

  return (
    <Card title="Emails" subtitle="Metadata only; email bodies are never stored.">
      <div className="inline-filters">
        {/* Same URL filter as the filter bar's Category, so the two always agree (and paging resets). */}
        <label className="inline-filter">
          <span>Category</span>
          <select value={filters.categoryId ?? ''} onChange={(e) => update({ categoryId: e.target.value || undefined })}>
            <option value="">All</option>
            {categories.all.map((c) => (
              <option key={c.id} value={String(c.id)}>
                {c.isActive ? c.name : `${c.name} (archived)`}
              </option>
            ))}
          </select>
        </label>
        <label className="inline-filter">
          <span>Review status</span>
          <select
            value={reviewStatus ?? ''}
            onChange={(e) =>
              setParams((current) => {
                const next = new URLSearchParams(current);
                if (e.target.value) next.set('reviewStatus', e.target.value);
                else next.delete('reviewStatus');
                next.delete('page');
                return next;
              })
            }
          >
            <option value="">All</option>
            {REVIEW_STATUSES.map((s) => (
              <option key={s} value={s}>
                {reviewStatusLabel(s)}
              </option>
            ))}
          </select>
        </label>
      </div>
      <QueryState query={emails} isEmpty={(p) => p.total === 0} empty="No emails for these filters.">
        {(p) => (
          <>
            <div className="table-scroll">
              <table className="data-table">
                <thead>
                  <tr>
                    <th scope="col">Received</th>
                    <th scope="col">Sender</th>
                    <th scope="col">Subject</th>
                    <th scope="col">Category</th>
                    <th scope="col" className="num">
                      Amount
                    </th>
                    <th scope="col">Review</th>
                    <th scope="col">Classified</th>
                  </tr>
                </thead>
                <tbody>
                  {p.items.map((e) => (
                    <tr key={e.id}>
                      <td className="nowrap">{formatDateTime(e.receivedAt)}</td>
                      <td>
                        <span className="primary-text">{e.fromName || e.fromAddress}</span>
                        <span className="secondary-text">{e.fromAddress}</span>
                      </td>
                      <td className="subject">{e.subject}</td>
                      <td>
                        <CategoryBadge id={e.categoryId} lookup={categories} />
                        <span className="secondary-text">{e.source === 'Llm' ? 'LLM' : 'Rules'}</span>
                      </td>
                      <td className="num nowrap">{e.amountMinor != null ? formatMoney(e.amountMinor, e.currency) : '—'}</td>
                      <td>
                        <span className={`badge badge-${e.reviewStatus.toLowerCase()}`}>{reviewStatusLabel(e.reviewStatus)}</span>
                      </td>
                      <td className="nowrap">{formatDateTime(e.classifiedAt)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <Pager page={p.page} pageSize={p.pageSize} total={p.total} onPage={setPage} />
          </>
        )}
      </QueryState>
    </Card>
  );
}
