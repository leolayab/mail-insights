import { useEffect, useState } from 'react';
import { CURRENCIES } from '../api/types';
import { useCategoryLookup } from '../lib/categories';
import { PRESETS, useFilters, type Preset } from '../lib/filters';
import { useAccounts } from '../lib/queries';

/** One row of filters above every card and table; state lives in the URL. */
export function FilterBar() {
  const { filters, update, reset } = useFilters();
  const [sender, setSender] = useState(filters.sender ?? '');
  const accounts = useAccounts();
  const categories = useCategoryLookup();
  const mailboxes = accounts.data?.accounts ?? [];

  useEffect(() => setSender(filters.sender ?? ''), [filters.sender]);

  return (
    <form
      className="filter-bar"
      aria-label="Filters"
      onSubmit={(e) => {
        e.preventDefault();
        update({ sender: sender.trim() || undefined });
      }}
    >
      <label>
        <span>Dates</span>
        <select value={filters.preset} onChange={(e) => update({ preset: e.target.value as Preset })}>
          {PRESETS.map((p) => (
            <option key={p.id} value={p.id}>
              {p.label}
            </option>
          ))}
        </select>
      </label>
      {filters.preset === 'custom' && (
        <>
          <label>
            <span>From</span>
            <input type="date" value={filters.from ?? ''} max={filters.to} onChange={(e) => update({ from: e.target.value || undefined })} />
          </label>
          <label>
            <span>To</span>
            <input type="date" value={filters.to ?? ''} min={filters.from} onChange={(e) => update({ to: e.target.value || undefined })} />
          </label>
        </>
      )}
      <label>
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
      <label>
        <span>Currency</span>
        <select value={filters.currency ?? ''} onChange={(e) => update({ currency: e.target.value || undefined })}>
          <option value="">All</option>
          {CURRENCIES.map((c) => (
            <option key={c} value={c}>
              {c}
            </option>
          ))}
        </select>
      </label>
      {(mailboxes.length > 1 || filters.account) && (
        <label>
          <span>Mailbox</span>
          <select value={filters.account ?? ''} onChange={(e) => update({ account: e.target.value || undefined })}>
            <option value="">All</option>
            {mailboxes.map((a) => (
              <option key={a.id} value={a.id}>
                {a.isDemo ? a.displayName : `${a.providerName} ${a.displayName}`}
              </option>
            ))}
          </select>
        </label>
      )}
      <label className="filter-sender">
        <span>Sender</span>
        <input
          type="search"
          placeholder="address or domain"
          value={sender}
          maxLength={254}
          onChange={(e) => setSender(e.target.value)}
          onBlur={() => update({ sender: sender.trim() || undefined })}
        />
      </label>
      <button type="button" className="button button-ghost" onClick={reset}>
        Clear
      </button>
    </form>
  );
}
