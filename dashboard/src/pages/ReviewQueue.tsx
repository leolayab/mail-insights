import { useState, type FormEvent } from 'react';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useSearchParams } from 'react-router-dom';
import { request } from '../api/client';
import { CURRENCIES, type ReviewItem, type ReviewRequest } from '../api/types';
import { CategoryBadge, useCategoryLookup, type CategoryLookup } from '../lib/categories';
import { Card } from '../components/Card';
import { Pager } from '../components/Pager';
import { QueryState } from '../components/States';
import { useFilters, usePage } from '../lib/filters';
import { formatDateTime, formatMoney, formatPercent } from '../lib/format';
import { useReviewQueue, useReviewReasons } from '../lib/queries';
import type { RuleSuggestionDto } from '../api/types';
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

function CorrectForm({ item, lookup, onDone, onCancel }: { item: ReviewItem; lookup: CategoryLookup; onDone: (body: ReviewRequest) => void; onCancel: () => void }) {
  // Only active categories can receive a classification; an archived current category must be changed.
  const current = lookup.byId(item.categoryId)?.isActive ? item.categoryId : (lookup.active.find((c) => !c.isSystem) ?? lookup.active[0])?.id;
  const [categoryId, setCategoryId] = useState<number | undefined>(current);
  const extraction = lookup.byId(categoryId)?.extractionType ?? 'None';

  const submit = (e: FormEvent<HTMLFormElement>) => {
    e.preventDefault();
    const form = new FormData(e.currentTarget);
    const amountText = text(form, 'amount');
    const amount = amountText === null ? null : Number(amountText.replace(',', '.'));
    const body: ReviewRequest = { action: 'Correct', categoryId: categoryId ?? null, purchase: null, statement: null, version: item.version };
    if (extraction === 'Purchase') {
      body.purchase = { merchant: text(form, 'merchant'), amount, currency: text(form, 'currency'), date: text(form, 'date'), orderId: text(form, 'orderId') };
    } else if (extraction === 'Statement') {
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
        <select value={categoryId ?? ''} onChange={(e) => setCategoryId(Number(e.target.value))}>
          {lookup.active.map((c) => (
            <option key={c.id} value={c.id}>
              {c.name}
            </option>
          ))}
        </select>
      </label>
      {extraction === 'Purchase' && (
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
      {extraction === 'Statement' && (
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

/**
 * After a correction to another category: "Always classify sender <domain> as <category>?". The rule is created only
 * when the person accepts; dismissing creates nothing.
 */
export function RuleSuggestion({ suggestion, lookup, onClose }: { suggestion: RuleSuggestionDto; lookup: CategoryLookup; onClose: () => void }) {
  const queryClient = useQueryClient();
  const accept = useMutation({
    mutationFn: () =>
      request('POST', `/api/categories/${suggestion.categoryId}/rules`, {
        body: { type: suggestion.type, value: suggestion.value, weight: suggestion.weight, isExclusion: false, isActive: true, note: 'From a review correction' },
      }),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ['data'] });
      onClose();
    },
  });
  return (
    <div className="banner banner-ok suggestion" role="status">
      Always classify sender <strong>{suggestion.value}</strong> as <strong>{lookup.nameOf(suggestion.categoryId)}</strong>?{' '}
      <button type="button" className="button button-small button-primary" disabled={accept.isPending} onClick={() => accept.mutate()}>
        Create rule
      </button>{' '}
      <button type="button" className="button button-small button-ghost" onClick={onClose}>
        No thanks
      </button>
      {accept.isError && <span className="error-text"> {accept.error instanceof Error ? accept.error.message : 'Could not create the rule.'}</span>}
    </div>
  );
}

/** Looks for a rule suggestion after a successful correction (204 = none). */
async function fetchSuggestion(emailId: string): Promise<RuleSuggestionDto | null> {
  const result = await request<RuleSuggestionDto | undefined>('GET', `/api/review-queue/${encodeURIComponent(emailId)}/rule-suggestion`);
  return result ?? null;
}

function ReviewRow({ item, lookup, onSuggestion }: { item: ReviewItem; lookup: CategoryLookup; onSuggestion: (s: RuleSuggestionDto) => void }) {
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
          {item.reviewStatus === 'Rejected' && <span className="badge badge-rejected">Rejected</span>} <strong><CategoryBadge id={item.categoryId} lookup={lookup} /></strong> via {item.source === 'Llm' ? 'LLM' : 'rules'} · confidence {formatPercent(item.confidence * 100)}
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
          lookup={lookup}
          onCancel={() => setCorrecting(false)}
          onDone={(body) => {
            // Continue from the save's own promise: the queue refresh can remove this row (and would drop a
            // per-call callback). The suggestion is kept by the page, which stays mounted.
            const changed = body.categoryId !== null && body.categoryId !== item.categoryId;
            review
              .mutateAsync(body)
              .then(async () => {
                setCorrecting(false);
                const suggestion = changed ? await fetchSuggestion(item.emailId) : null;
                if (suggestion) onSuggestion(suggestion);
              })
              .catch(() => undefined); // The error is shown from review.isError.
          }}
        />
      ) : item.reviewStatus === 'Rejected' ? (
        <div className="actions">
          <button type="button" className="button button-small" disabled={busy} onClick={() => setCorrecting(true)}>
            Assign category
          </button>
        </div>
      ) : (
        <div className="actions">
          <button type="button" className="button button-small" disabled={busy} onClick={() => review.mutate({ action: 'Approve', categoryId: null, purchase: null, statement: null, version: item.version })}>
            Approve
          </button>
          <button type="button" className="button button-small" disabled={busy} onClick={() => setCorrecting(true)}>
            Correct
          </button>
          <button type="button" className="button button-small button-danger" disabled={busy} onClick={() => review.mutate({ action: 'Reject', categoryId: null, purchase: null, statement: null, version: item.version })}>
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
  const reason = params.get('reason') ?? undefined;
  const status = view === 'rejected' ? 'Rejected' : undefined;
  const queue = useReviewQueue({ ...query, status, reason, page, pageSize: PAGE_SIZE });
  const reasons = useReviewReasons({ ...query, status });
  const lookup = useCategoryLookup();
  const [suggestion, setSuggestion] = useState<RuleSuggestionDto | null>(null);

  const showReason = (next: string) =>
    setParams((current) => {
      const updated = new URLSearchParams(current);
      if (next) updated.set('reason', next);
      else updated.delete('reason');
      updated.delete('page');
      return updated;
    });
  const tracker = useRunTracker();

  const showView = (next: View) =>
    setParams((current) => {
      const updated = new URLSearchParams(current);
      if (next === 'rejected') updated.set('view', 'rejected');
      else updated.delete('view');
      updated.delete('page');
      updated.delete('reason');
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
      {suggestion && <RuleSuggestion suggestion={suggestion} lookup={lookup} onClose={() => setSuggestion(null)} />}
      {(reasons.data?.length ?? 0) > 0 && (
        <label className="reason-filter">
          <span>Reason</span>
          <select value={reason ?? ''} onChange={(e) => showReason(e.target.value)}>
            <option value="">All reasons</option>
            {reasons.data!.map((r) => (
              <option key={r.reason} value={r.reason}>
                {r.reason} ({r.count})
              </option>
            ))}
          </select>
        </label>
      )}
      {view === 'pending' && reasons.data?.some((r) => r.reason === 'CategoryReset') && (
        <p className="hint">
          Items marked <strong>CategoryReset</strong> were classified before categories became yours: they were moved to Other. The
          second reason shows the category they had. Assign each one with Correct, or create your categories in Settings and use
          Reprocess with model.
        </p>
      )}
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
                <ReviewRow key={item.emailId} item={item} lookup={lookup} onSuggestion={setSuggestion} />
              ))}
            </ul>
            <Pager page={p.page} pageSize={p.pageSize} total={p.total} onPage={setPage} />
          </>
        )}
      </QueryState>
    </Card>
  );
}
