import { useId, useState, type ReactNode } from 'react';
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

/** "Show as table" disclosure: every value a chart shows is also reachable as text. */
function TableView({ data, format, labelHeader, valueHeader }: { data: Point[]; format: (v: number) => string; labelHeader: string; valueHeader: string }) {
  const [open, setOpen] = useState(false);
  const id = useId();
  return (
    <div className="table-view">
      <button type="button" className="link-button" aria-expanded={open} aria-controls={id} onClick={() => setOpen(!open)}>
        {open ? 'Hide table' : 'Show as table'}
      </button>
      {open && (
        <div className="table-scroll" id={id}>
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
              {data.map((d) => (
                <tr key={d.key}>
                  <td>{d.label}</td>
                  <td className="num">{format(d.value)}</td>
                </tr>
              ))}
            </tbody>
          </table>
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

/** Ranked horizontal bars with the value at each bar's tip (as text, never in the series color). */
export function RankedBars({
  data,
  color,
  format,
  labelHeader,
  valueHeader,
}: {
  data: Point[];
  color: string;
  format: (v: number) => string;
  labelHeader: string;
  valueHeader: string;
}): ReactNode {
  const max = Math.max(...data.map((d) => d.value), 1);
  return (
    <figure className="chart">
      <ol className="ranked-bars">
        {data.map((d) => (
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
