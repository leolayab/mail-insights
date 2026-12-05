const cop = new Intl.NumberFormat('es-CO', { style: 'currency', currency: 'COP', minimumFractionDigits: 0, maximumFractionDigits: 0 });
const usd = new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD', minimumFractionDigits: 2, maximumFractionDigits: 2 });
const copCompact = new Intl.NumberFormat('es-CO', { style: 'currency', currency: 'COP', notation: 'compact', maximumFractionDigits: 1 });
const usdCompact = new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD', notation: 'compact', maximumFractionDigits: 1 });

/** Amounts arrive in minor units (2 decimals for COP and USD). COP shows no decimals (es-CO), USD two (en-US). */
export function formatMoney(amountMinor: number | null | undefined, currency: string | null | undefined): string {
  if (amountMinor === null || amountMinor === undefined || !currency) return '—';
  const major = amountMinor / 100;
  if (currency === 'COP') return cop.format(major);
  if (currency === 'USD') return usd.format(major);
  return `${major.toFixed(2)} ${currency}`;
}

/** Short axis ticks: "$ 1,3 M" (COP) or "$1.2K" (USD). */
export function formatMoneyCompact(amountMinor: number, currency: string): string {
  const major = amountMinor / 100;
  return currency === 'COP' ? copCompact.format(major) : usdCompact.format(major);
}

const dateTime = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' });
const dateOnly = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium' });

export function formatDateTime(iso: string | null | undefined): string {
  if (!iso) return '—';
  const d = new Date(iso);
  return Number.isNaN(d.getTime()) ? '—' : dateTime.format(d);
}

/** "yyyy-MM-dd" as a local calendar date (no UTC shift). */
export function formatDay(day: string): string {
  const [y, m, d] = day.split('-').map(Number);
  if (!y || !m || !d) return day;
  return dateOnly.format(new Date(y, m - 1, d));
}

export function formatMonth(month: string): string {
  const [y, m] = month.split('-').map(Number);
  if (!y || !m) return month;
  return new Intl.DateTimeFormat(undefined, { month: 'short', year: 'numeric' }).format(new Date(y, m - 1, 1));
}

export function formatPercent(value: number): string {
  return `${value.toLocaleString(undefined, { maximumFractionDigits: 1 })}%`;
}

export function formatCount(value: number): string {
  return value.toLocaleString();
}

const STATUS_LABELS: Record<string, string> = {
  NotRequired: 'Accepted',
  Pending: 'In review',
  Approved: 'Approved',
  Corrected: 'Corrected',
  Rejected: 'Rejected',
};

export function reviewStatusLabel(status: string): string {
  return STATUS_LABELS[status] ?? status;
}

/** File size: 512 B, 1.2 KB, 3.4 MB. */
export function formatBytes(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  const units = ['KB', 'MB', 'GB'];
  let value = bytes / 1024;
  let unit = 0;
  while (value >= 1024 && unit < units.length - 1) {
    value /= 1024;
    unit++;
  }
  return `${value.toLocaleString('en-US', { maximumFractionDigits: 1 })} ${units[unit]}`;
}
