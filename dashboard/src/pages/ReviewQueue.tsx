import { useState, type FormEvent } from 'react';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useSearchParams } from 'react-router-dom';
import { request } from '../api/client';
import { CATEGORIES, CURRENCIES, type EmailCategory, type ReviewItem, type ReviewRequest } from '../api/types';
import { Card } from '../components/Card';
import { Pager } from '../components/Pager';
import { QueryState } from '../components/States';
import { useFilters, usePage } from '../lib/filters';
import { formatDateTime, formatMoney, formatPercent } from '../lib/format';
import { useReviewQueue } from '../lib/queries';
import { useRunTracker } from '../lib/runTracker';

const PAGE_SIZE = 20;

function useReview(emailId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (body: ReviewRequest) => request<void>('PATCH', `/api/review-queue/${encodeURIComponent(emailId)}`, { body }),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: ['data'] }),
  });
}

function Extracted({ item }: { item: ReviewItem }) {
  if (item.purchase) {
    const p = item.purchase;
    return (
      <dl className="extracted">
        <dt>Merchant</dt>
        <dd>{p.merchant ?? '—'}</dd>
        <dt>Amount</dt>
        <dd>{formatMoney(p.amountMinor, p.currency)}</dd>
        <dt>Date</dt>
        <dd>{p.date ?? '—'}</dd>
        <dt>Order</dt>
        <dd>
          {p.orderId ?? '—'}
          {p.isDuplicate && <span className="badge badge-pending">duplicate</span>}
        </dd>
      </dl>
    );
  }
  if (item.statement) {
    const s = item.statement;
    return (
      <dl className="extracted">
        <dt>Institution</dt>
        <dd>{s.institution ?? '—'}</dd>
        <dt>Type</dt>
        <dd>{s.type ?? '—'}</dd>
        <dt>Period</dt>
        <dd>{s.period ?? '—'}</dd>
        <dt>Amount</dt>
        <dd>{formatMoney(s.amountMinor, s.currency)}</dd>
      </dl>
    );
  }
  return <span className="secondary-text">No extracted values</span>;
}

const text = (form: FormData, name: string) => {
  const v = String(form.get(name) ?? '').trim();
  return v === '' ? null : v;
};

function CorrectForm({ item, onDone, onCancel }: { item: ReviewItem; onDone: (body: ReviewRequest) => void; onCancel: () => void }) {
  const [category, setCategory] = useState<EmailCategory>(item.category);

  const submit = (e: FormEvent<HTMLFormElement>) => {
    e.preventDefault();
    const form = new FormData(e.currentTarget);
    const amountText = text(form, 'amount');
    const amount = amountText === null ? null : Number(amountText.replace(',', '.'));
    const body: ReviewRequest = { action: 'Correct', category, purchase: null, statement: null, version: item.version };
    if (category === 'Purchases') {
      body.purchase = { merchant: text(form, 'merchant'), amount, currency: text(form, 'currency'), date: text(form, 'date'), orderId: text(form, 'orderId') };
    } else if (category === 'Financial') {
      body.statement = { institution: text(form, 'institution'), type: text(form, 'type'), period: text(form, 'period'), amount, currency: amount === null ? null : text(form, 'currency') };
    }
    onDone(body);
  };

  const p = item.purchase;
  const s = item.statement;
  return (
    <form className="correct-form" onSubmit={submit} aria-label={`Correct ${item.subject}`}>
      <label>
        <span>Category</span>
        <select value={category} onChange={(e) => setCategory(e.target.value as EmailCategory)}>
          {CATEGORIES.map((c) => (
            <option key={c} value={c}>
              {c}
            </option>
          ))}
        </select>
      </label>
      {category === 'Purchases' && (
        <>
          <label>
            <span>Merchant</span>
            <input name="merchant" defaultValue={p?.merchant ?? ''} maxLength={200} />
          </label>
          <label>
            <span>Amount</span>
            <input name="amount" inputMode="decimal" defaultValue={p?.amountMinor != null ? String(p.amountMinor / 100) : ''} />
          </label>
          <label>
            <span>Currency</span>
            <select name="currency" defaultValue={p?.currency ?? 'COP'}>
              {CURRENCIES.map((c) => (
                <option key={c}>{c}</option>
              ))}
            </select>
          </label>
          <label>
            <span>Date</span>
            <input name="date" type="date" defaultValue={p?.date ?? ''} />
          </label>
          <label>
            <span>Order id</span>
            <input name="orderId" defaultValue={p?.orderId ?? ''} maxLength={100} />
          </label>
        </>
      )}
      {category === 'Financial' && (
        <>
          <label>
            <span>Institution</span>
            <input name="institution" defaultValue={s?.institution ?? ''} maxLength={200} />
          </label>
          <label>
            <span>Type</span>
            <select name="type" defaultValue={s?.type ?? 'statement'}>
              <option value="statement">statement</option>
              <option value="alert">alert</option>
            </select>
          </label>
          <label>
            <span>Period</span>
            <input name="period" placeholder="2026-08 or 2026-Q3" defaultValue={s?.period ?? ''} />
          </label>
          <label>
            <span>Amount</span>
            <input name="amount" inputMode="decimal" defaultValue={s?.amountMinor != null ? String(s.amountMinor / 100) : ''} />
          </label>
          <label>
            <span>Currency</span>
            <select name="currency" defaultValue={s?.currency ?? 'COP'}>
              {CURRENCIES.map((c) => (
                <option key={c}>{c}</option>
              ))}
            </select>
          </label>
        </>
      )}
      <div className="actions">
        <button type="submit" className="button button-primary button-small">
          {item.reviewStatus === 'Rejected' ? 'Assign category' : 'Save correction'}
        </button>
        <button type="button" className="button button-ghost button-small" onClick={onCancel}>
          Cancel
        </button>
      </div>
    </form>
  );
}

function ReviewRow({ item }: { item: ReviewItem }) {
  const review = useReview(item.emailId);
  const [correcting, setCorrecting] = useState(false);
  const busy = review.isPending;

  return (
    <li className="review-item">
      <div className="review-meta">
        <span className="primary-text">{item.subject}</span>
        <span className="secondary-text">
          {item.fromName || item.fromAddress} · {item.fromAddress} · {formatDateTime(item.receivedAt)}
        </span>
        <span>
          {item.reviewStatus === 'Rejected' && <span className="badge badge-rejected">Rejected</span>} <strong>{item.category}</strong> via {item.source === 'Llm' ? 'LLM' : 'rules'} · confidence {formatPercent(item.confidence * 100)}
        </span>
        <ul className="reasons" aria-label="Review reasons">
          {item.reviewReasons.map((r) => (
            <li key={r} className="badge badge-pending">
              {r}
            </li>
          ))}
        </ul>
      </div>
      <Extracted item={item} />
      {correcting ? (
        <CorrectForm
          item={item}
          onCancel={() => setCorrecting(false)}
          onDone={(body) => review.mutate(body, { onSuccess: () => setCorrecting(false) })}
        />
      ) : item.reviewStatus === 'Rejected' ? (
        <div className="actions">
          <button type="button" className="button button-small" disabled={busy} onClick={() => setCorrecting(true)}>
            Assign category
          </button>
        </div>
      ) : (
        <div className="actions">
          <button type="button" className="button button-small" disabled={busy} onClick={() => review.mutate({ action: 'Approve', category: null, purchase: null, statement: null, version: item.version })}>
            Approve
          </button>
          <button type="button" className="button button-small" disabled={busy} onClick={() => setCorrecting(true)}>
            Correct
          </button>
          <button type="button" className="button button-small button-danger" disabled={busy} onClick={() => review.mutate({ action: 'Reject', category: null, purchase: null, statement: null, version: item.version })}>
            Reject
          </button>
        </div>
      )}
      {review.isError && (
        <p className="error-text" role="alert">
          {review.error instanceof Error ? review.error.message : 'Could not save the review.'}
        </p>
      )}
    </li>
  );
}

type View = 'pending' | 'rejected';

export function ReviewQueuePage() {
  const { query } = useFilters();
  const [page, setPage] = usePage();
  const [params, setParams] = useSearchParams();
  const view: View = params.get('view') === 'rejected' ? 'rejected' : 'pending';
  const queue = useReviewQueue({ ...query, status: view === 'rejected' ? 'Rejected' : undefined, page, pageSize: PAGE_SIZE });
  const tracker = useRunTracker();

  const showView = (next: View) =>
    setParams((current) => {
      const updated = new URLSearchParams(current);
      if (next === 'rejected') updated.set('view', 'rejected');
      else updated.delete('view');
      updated.delete('page');
      return updated;
    });

  return (
    <Card
      title="Review queue"
      subtitle={
        view === 'rejected'
          ? 'Rejected items never count. Assign the right category (and values) to accept one as corrected.'
          : 'Nothing here counts in the totals until you approve or correct it. Rejected items never count.'
      }
    >
      <div className="tabs" role="tablist" aria-label="Review views">
        <button type="button" role="tab" aria-selected={view === 'pending'} className="tab" onClick={() => showView('pending')}>
          Waiting for review
        </button>
        <button type="button" role="tab" aria-selected={view === 'rejected'} className="tab" onClick={() => showView('rejected')}>
          Rejected
        </button>
      </div>
      {view === 'pending' && (queue.data?.total ?? 0) > 0 && (
        <div className="reprocess">
          <button type="button" className="button button-small" disabled={tracker.active} onClick={() => tracker.start('reprocess-review')}>
            Reprocess with model
          </button>
          <span className="secondary-text">
            Sends every item waiting for review back through the pipeline. Approved, corrected and rejected items are never touched.
          </span>
        </div>
      )}
      <QueryState query={queue} isEmpty={(p) => p.total === 0} empty={view === 'rejected' ? 'No rejected emails.' : 'Nothing to review.'}>
        {(p) => (
          <>
            <ul className="review-list">
              {p.items.map((item) => (
                <ReviewRow key={item.emailId} item={item} />
              ))}
            </ul>
            <Pager page={p.page} pageSize={p.pageSize} total={p.total} onPage={setPage} />
          </>
        )}
      </QueryState>
    </Card>
  );
}
