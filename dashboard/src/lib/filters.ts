import { useCallback, useMemo } from 'react';
import { useSearchParams } from 'react-router-dom';
import { CATEGORIES, CURRENCIES } from '../api/types';
import type { Query } from '../api/client';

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
  category?: string;
  sender?: string;
  currency?: string;
}

const pad = (n: number) => String(n).padStart(2, '0');

/** Local calendar date as yyyy-MM-dd. */
export function isoDate(d: Date): string {
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
}

/** Date bounds for a preset, relative to `today` (local). */
export function rangeFor(preset: Preset, today: Date, custom: { from?: string; to?: string } = {}): { from?: string; to?: string } {
  switch (preset) {
    case 'today':
      return { from: isoDate(today), to: isoDate(today) };
    case '7d': {
      const start = new Date(today);
      start.setDate(start.getDate() - 6);
      return { from: isoDate(start), to: isoDate(today) };
    }
    case 'month':
      return { from: isoDate(new Date(today.getFullYear(), today.getMonth(), 1)), to: isoDate(today) };
    case 'custom':
      return { from: custom.from, to: custom.to };
    default:
      return {};
  }
}

const DATE = /^\d{4}-\d{2}-\d{2}$/;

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
    category: pick('category', (v) => (CATEGORIES as string[]).includes(v)),
    sender: pick('sender', (v) => v.length <= 254),
    currency: pick('currency', (v) => (CURRENCIES as readonly string[]).includes(v)),
  };
}

/** API query for the filters (dates resolved from the preset). */
export function toQuery(filters: Filters, today = new Date()): Query {
  const { from, to } = rangeFor(filters.preset, today, filters);
  return { from, to, category: filters.category, sender: filters.sender, currency: filters.currency };
}

/** Filters kept in the URL query string, so a view can be bookmarked or shared. Changing a filter resets paging. */
export function useFilters() {
  const [params, setParams] = useSearchParams();
  const filters = useMemo(() => readFilters(params), [params]);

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

  return { filters, query: toQuery(filters), update, reset };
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
