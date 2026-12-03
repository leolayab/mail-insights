import { useId, useState, type ReactNode } from 'react';
import { PAGE_SIZES, Pager } from './Pager';
import { Bar, BarChart, CartesianGrid, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts';

/** Categorical slots from the reference palette; color follows the entity (COP is always slot 1, USD slot 2). */
export const SERIES = { cop: 'var(--series-1)', usd: 'var(--series-2)', count: 'var(--series-1)' } as const;

export interface Point {
  key: string;
  label: string;
  value: number;
}

function ChartTooltip({ active, payload, format }: { active?: boolean; payload?: { payload: Point }[]; format: (v: number) => string }) {
  const point = payload?.[0]?.payload;
  if (!active || !point) return null;
  return (
    <div className="chart-tooltip">
      <strong>{format(point.value)}</strong>
      <span>{point.label}</span>
    </div>
  );
}

/**
 * "Show as table" disclosure: every value a chart shows is also reachable as text.
 * Paged (5 rows by default, Rows select for more); back to page 1 when the rows change.
 */
function TableView({ data, format, labelHeader, valueHeader }: { data: Point[]; format: (v: number) => string; labelHeader: string; valueHeader: string }) {
  const [open, setOpen] = useState(false);
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState<number>(PAGE_SIZES[0]);
  // Callers rebuild data on every render, so compare content, not identity.
  const signature = data.map((d) => `${d.key}\u0000${d.label}\u0000${d.value}`).join('\u0001');
  const [seen, setSeen] = useState(signature);
  if (seen !== signature) {
    setSeen(signature);
    setPage(1);
  }
  const id = useId();
  const pages = Math.max(1, Math.ceil(data.length / pageSize));
  const current = Math.min(page, pages);
  const rows = data.slice((current - 1) * pageSize, current * pageSize);
  return (
    <div className="table-view">
      <button type="button" className="link-button" aria-expanded={open} aria-controls={id} onClick={() => setOpen(!open)}>
        {open ? 'Hide table' : 'Show as table'}
      </button>
      {open && (
        <div id={id}>
          <div className="table-scroll">
            <table className="data-table compact">
              <thead>
                <tr>
                  <th scope="col">{labelHeader}</th>
                  <th scope="col" className="num">
                    {valueHeader}
                  </th>
                </tr>
              </thead>
              <tbody>
                {rows.map((d) => (
                  <tr key={d.key}>
                    <td>{d.label}</td>
                    <td className="num">{format(d.value)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <Pager
            page={current}
            pageSize={pageSize}
            total={data.length}
            onPage={setPage}
            onPageSize={(size) => {
              setPageSize(size);
              setPage(1);
            }}
          />
        </div>
      )}
    </div>
  );
}

const axisTick = { fill: 'var(--text-muted)', fontSize: 12 };

/** Single-series columns over time (one currency or one count per chart: never two scales on one axis). */
export function ColumnChart({
  data,
  color,
  format,
  formatTick,
  ariaLabel,
  labelHeader,
  valueHeader,
}: {
  data: Point[];
  color: string;
  format: (v: number) => string;
  formatTick: (v: number) => string;
  ariaLabel: string;
  labelHeader: string;
  valueHeader: string;
}) {
  return (
    <figure className="chart">
      <div className="chart-plot" role="img" aria-label={ariaLabel}>
        <ResponsiveContainer width="100%" height={220}>
          <BarChart data={data} margin={{ top: 8, right: 8, bottom: 0, left: 0 }} barCategoryGap="20%">
            <CartesianGrid vertical={false} stroke="var(--grid)" />
            <XAxis dataKey="label" tick={axisTick} tickLine={false} axisLine={{ stroke: 'var(--axis)' }} interval="preserveStartEnd" minTickGap={12} />
            <YAxis tick={axisTick} tickLine={false} axisLine={false} tickFormatter={formatTick} width={64} allowDecimals={false} />
            <Tooltip cursor={{ fill: 'var(--hover-wash)', stroke: 'none' }} content={<ChartTooltip format={format} />} isAnimationActive={false} />
            <Bar dataKey="value" fill={color} radius={[4, 4, 0, 0]} maxBarSize={24} isAnimationActive={false} />
          </BarChart>
        </ResponsiveContainer>
      </div>
      <TableView data={data} format={format} labelHeader={labelHeader} valueHeader={valueHeader} />
    </figure>
  );
}

/**
 * Ranked horizontal bars with the value at each bar's tip (as text, never in the series color).
 * data is already ranked: the bars show the first `top`, the table every row.
 */
export function RankedBars({
  data,
  top = data.length,
  color,
  format,
  labelHeader,
  valueHeader,
}: {
  data: Point[];
  top?: number;
  color: string;
  format: (v: number) => string;
  labelHeader: string;
  valueHeader: string;
}): ReactNode {
  const bars = data.slice(0, top);
  const max = Math.max(...bars.map((d) => d.value), 1);
  return (
    <figure className="chart">
      <ol className="ranked-bars">
        {bars.map((d) => (
          <li key={d.key} title={`${d.label}: ${format(d.value)}`}>
            <span className="ranked-label">{d.label}</span>
            <span className="ranked-track">
              <span className="ranked-bar" style={{ width: `${Math.max((d.value / max) * 100, 1)}%`, background: color }} />
              <span className="ranked-value">{format(d.value)}</span>
            </span>
          </li>
        ))}
      </ol>
      <TableView data={data} format={format} labelHeader={labelHeader} valueHeader={valueHeader} />
    </figure>
  );
}
