import { useCallback, useMemo } from 'react';
import { useSearchParams } from 'react-router-dom';
import { CURRENCIES } from '../api/types';
import type { Query } from '../api/client';
import { useAppSettings } from './queries';

export const PRESETS = [
  { id: 'today', label: 'Today' },
  { id: '7d', label: 'Last 7 days' },
  { id: 'month', label: 'This month' },
  { id: 'all', label: 'All time' },
  { id: 'custom', label: 'Custom range' },
] as const;

export type Preset = (typeof PRESETS)[number]['id'];

export interface Filters {
  preset: Preset;
  from?: string;
  to?: string;
  /** Category id (GET /api/categories), as text. */
  categoryId?: string;
  sender?: string;
  currency?: string;
  /** Mailbox id (GET /api/accounts). */
  account?: string;
}

const pad = (n: number) => String(n).padStart(2, '0');

/** A UTC calendar date as yyyy-MM-dd. */
const iso = (d: Date) => `${d.getUTCFullYear()}-${pad(d.getUTCMonth() + 1)}-${pad(d.getUTCDate())}`;

/** The browser's own zone, used until the app zone is known. */
export const browserZone = () => Intl.DateTimeFormat().resolvedOptions().timeZone;

/**
 * Today's date (yyyy-MM-dd) in an IANA time zone. The API reads from/to in App:TimeZone, so presets must use that
 * zone, not the browser's. An unknown zone falls back to the browser's.
 */
export function todayIn(timeZone: string, now: Date = new Date()): string {
  let format: Intl.DateTimeFormat;
  try {
    format = new Intl.DateTimeFormat('en-CA', { timeZone, year: 'numeric', month: '2-digit', day: '2-digit' });
  } catch {
    format = new Intl.DateTimeFormat('en-CA', { year: 'numeric', month: '2-digit', day: '2-digit' });
  }
  const parts = Object.fromEntries(format.formatToParts(now).map((p) => [p.type, p.value]));
  return `${parts.year}-${parts.month}-${parts.day}`;
}

/** Date bounds for a preset, from today's date (yyyy-MM-dd) in the app zone. */
export function rangeFor(preset: Preset, today: string, custom: { from?: string; to?: string } = {}): { from?: string; to?: string } {
  const [y, m, d] = today.split('-').map(Number) as [number, number, number];
  switch (preset) {
    case 'today':
      return { from: today, to: today };
    case '7d':
      return { from: iso(new Date(Date.UTC(y, m - 1, d - 6))), to: today };
    case 'month':
      return { from: iso(new Date(Date.UTC(y, m - 1, 1))), to: today };
    case 'custom':
      return { from: custom.from, to: custom.to };
    default:
      return {};
  }
}

const DATE = /^\d{4}-\d{2}-\d{2}$/;
const GUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** Reads filters from the URL, ignoring values the API would reject. */
export function readFilters(params: URLSearchParams): Filters {
  const preset = (PRESETS.find((p) => p.id === params.get('preset'))?.id ?? 'all') as Preset;
  const pick = (name: string, ok: (v: string) => boolean) => {
    const v = params.get(name)?.trim();
    return v && ok(v) ? v : undefined;
  };
  return {
    preset,
    from: pick('from', (v) => DATE.test(v)),
    to: pick('to', (v) => DATE.test(v)),
    categoryId: pick('categoryId', (v) => /^[1-9]\d{0,8}$/.test(v)),
    sender: pick('sender', (v) => v.length <= 254),
    currency: pick('currency', (v) => (CURRENCIES as readonly string[]).includes(v)),
    account: pick('account', (v) => GUID.test(v)),
  };
}

/** API query for the filters (dates resolved from the preset and today's date in the app zone). */
export function toQuery(filters: Filters, today: string): Query {
  const { from, to } = rangeFor(filters.preset, today, filters);
  return { from, to, categoryId: filters.categoryId, sender: filters.sender, currency: filters.currency, account: filters.account };
}

/** Filters kept in the URL query string, so a view can be bookmarked or shared. Changing a filter resets paging. */
export function useFilters() {
  const [params, setParams] = useSearchParams();
  const filters = useMemo(() => readFilters(params), [params]);
  const settings = useAppSettings();
  const today = todayIn(settings.data?.timeZone ?? browserZone());

  const update = useCallback(
    (patch: Partial<Filters>) => {
      setParams((current) => {
        const next = new URLSearchParams(current);
        for (const [key, value] of Object.entries(patch)) {
          if (value === undefined || value === '' || (key === 'preset' && value === 'all')) next.delete(key);
          else next.set(key, String(value));
        }
        if (patch.preset && patch.preset !== 'custom') {
          next.delete('from');
          next.delete('to');
        }
        next.delete('page');
        return next;
      });
    },
    [setParams],
  );

  const reset = useCallback(() => setParams(new URLSearchParams()), [setParams]);

  return { filters, today, query: toQuery(filters, today), update, reset };
}

/** Page number kept in the URL (?page=). */
export function usePage(): [number, (page: number) => void] {
  const [params, setParams] = useSearchParams();
  const raw = Number(params.get('page'));
  const page = Number.isInteger(raw) && raw > 0 ? raw : 1;
  const setPage = useCallback(
    (p: number) =>
      setParams((current) => {
        const next = new URLSearchParams(current);
        if (p <= 1) next.delete('page');
        else next.set('page', String(p));
        return next;
      }),
    [setParams],
  );
  return [page, setPage];
}
