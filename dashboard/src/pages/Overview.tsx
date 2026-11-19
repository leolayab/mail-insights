import { Card } from '../components/Card';
import { ColumnChart, RankedBars, SERIES, type Point } from '../components/charts';
import { QueryState } from '../components/States';
import { CURRENCIES, type Currency, type DayTotal, type MonthTotal } from '../api/types';
import { rangeFor, useFilters } from '../lib/filters';
import { formatCount, formatDateTime, formatDay, formatMoney, formatMoneyCompact, formatMonth, formatPercent } from '../lib/format';
import {
  useAdsBySender,
  useEducationByMonth,
  usePurchasesByDay,
  usePurchasesByMonth,
  useStatements,
  useSummary,
  useTopMerchants,
} from '../lib/queries';
import type { Query } from '../api/client';

const colorOf = (currency: string) => (currency === 'USD' ? SERIES.usd : SERIES.cop);

export function SummaryCards({ query }: { query: Query }) {
  const summary = useSummary(query);
  return (
    <Card title="Summary" subtitle="Counts and totals include trusted data only: accepted by validation or approved in review.">
      <QueryState query={summary} isEmpty={(s) => s.totalEmails === 0} empty="No classified emails for these filters yet. Use Run now to process new email.">
        {(s) => (
          <>
            <div className="tiles">
              <div className="tile">
                <span className="tile-label">Emails</span>
                <span className="tile-value">{formatCount(s.totalEmails)}</span>
                <span className="tile-note">{formatCount(s.trustedEmails)} trusted</span>
              </div>
              <div className="tile">
                <span className="tile-label">In review</span>
                <span className="tile-value">{formatCount(s.inReview)}</span>
                <span className="tile-note">{formatPercent(s.inReviewPercent)} of emails · excluded from totals</span>
              </div>
              <div className="tile">
                <span className="tile-label">Decided by</span>
                <span className="tile-value">{formatPercent(s.byRulesPercent)}</span>
                <span className="tile-note">rules · {formatPercent(s.byLlmPercent)} LLM</span>
              </div>
              {CURRENCIES.map((c) => {
                const total = s.totals.find((t) => t.currency === c);
                return (
                  <div className="tile" key={c}>
                    <span className="tile-label">Purchases {c}</span>
                    <span className="tile-value">{formatMoney(total?.amountMinor ?? 0, c)}</span>
                    <span className="tile-note">
                      {formatCount(total?.count ?? 0)} purchase{total?.count === 1 ? '' : 's'}
                    </span>
                  </div>
                );
              })}
            </div>
            <ul className="category-counts" aria-label="Trusted emails per category">
              {s.categories.map((c) => (
                <li key={c.category}>
                  <span>{c.category}</span>
                  <strong>{formatCount(c.count)}</strong>
                </li>
              ))}
            </ul>
          </>
        )}
      </QueryState>
    </Card>
  );
}

function toPoints(rows: (DayTotal | MonthTotal)[], currency: Currency, byDay: boolean): Point[] {
  return rows
    .filter((r) => r.currency === currency)
    .map((r) => {
      const key = 'date' in r ? r.date : r.month;
      return { key, label: byDay ? formatDay(key) : formatMonth(key), value: r.amountMinor };
    });
}

/** By day for ranges up to ~2 months, by month otherwise. One chart per currency: COP and USD are never on one axis. */
function PurchasesOverTime({ query }: { query: Query }) {
  const { filters, today } = useFilters();
  const { from, to } = rangeFor(filters.preset, today, filters);
  const days = from && to ? (Date.parse(to) - Date.parse(from)) / 86_400_000 : Infinity;
  const byDay = days <= 62;
  const daily = usePurchasesByDay(query, byDay);
  const monthly = usePurchasesByMonth(query, !byDay);
  const result = byDay ? daily : monthly;
  const currencies = CURRENCIES.filter((c) => !filters.currency || c === filters.currency);

  return (
    <Card title="Purchases over time" subtitle={`Trusted purchases ${byDay ? 'per day' : 'per month'}, one chart per currency (never converted).`} className="span-2">
      <QueryState query={result as typeof daily} isEmpty={(rows) => rows.length === 0} empty="No trusted purchases for these filters.">
        {(rows) => (
          <div className="chart-grid">
            {currencies.map((c) => {
              const points = toPoints(rows, c, byDay);
              return (
                <div key={c}>
                  <h3 className="chart-title">{c}</h3>
                  {points.length === 0 ? (
                    <p className="state state-empty">No {c} purchases.</p>
                  ) : (
                    <ColumnChart
                      data={points}
                      color={colorOf(c)}
                      format={(v) => formatMoney(v, c)}
                      formatTick={(v) => formatMoneyCompact(v, c)}
                      ariaLabel={`Purchases in ${c} ${byDay ? 'per day' : 'per month'}`}
                      labelHeader={byDay ? 'Day' : 'Month'}
                      valueHeader={`Total ${c}`}
                    />
                  )}
                </div>
              );
            })}
          </div>
        )}
      </QueryState>
    </Card>
  );
}

function TopMerchants({ query }: { query: Query }) {
  const merchants = useTopMerchants(query);
  return (
    <Card title="Top merchants" subtitle="By trusted spend, ranked within each currency.">
      <QueryState query={merchants} isEmpty={(rows) => rows.length === 0} empty="No trusted purchases for these filters.">
        {(rows) => (
          <>
            {CURRENCIES.filter((c) => rows.some((r) => r.currency === c)).map((c) => (
              <div key={c}>
                <h3 className="chart-title">{c}</h3>
                <RankedBars
                  data={rows.filter((r) => r.currency === c).map((r) => ({ key: `${c}-${r.merchant}`, label: r.merchant, value: r.amountMinor }))}
                  color={colorOf(c)}
                  format={(v) => formatMoney(v, c)}
                  labelHeader="Merchant"
                  valueHeader={`Total ${c}`}
                />
              </div>
            ))}
          </>
        )}
      </QueryState>
    </Card>
  );
}

export function AdsBySender({ query }: { query: Query }) {
  const ads = useAdsBySender(query);
  return (
    <Card title="Ads by sender" subtitle="Trusted Advertising emails per sender.">
      <QueryState query={ads} isEmpty={(rows) => rows.length === 0} empty="No advertising emails for these filters.">
        {(rows) => (
          <RankedBars
            data={rows.map((r) => ({ key: r.sender, label: r.name || r.sender, value: r.count }))}
            color={SERIES.count}
            format={formatCount}
            labelHeader="Sender"
            valueHeader="Emails"
          />
        )}
      </QueryState>
    </Card>
  );
}

function EducationByMonth({ query }: { query: Query }) {
  const education = useEducationByMonth(query);
  return (
    <Card title="Education by month" subtitle="Trusted Education emails per month.">
      <QueryState query={education} isEmpty={(rows) => rows.length === 0} empty="No education emails for these filters.">
        {(rows) => (
          <>
            <ColumnChart
              data={rows.map((r) => ({ key: r.month, label: formatMonth(r.month), value: r.count }))}
              color={SERIES.count}
              format={formatCount}
              formatTick={formatCount}
              ariaLabel="Education emails per month"
              labelHeader="Month"
              valueHeader="Emails"
            />
            <details className="senders">
              <summary>Senders per month</summary>
              <ul>
                {rows.map((r) => (
                  <li key={r.month}>
                    <strong>{formatMonth(r.month)}</strong>: {r.senders.map((s) => `${s.name || s.sender} (${s.count})`).join(', ')}
                  </li>
                ))}
              </ul>
            </details>
          </>
        )}
      </QueryState>
    </Card>
  );
}

function Statements({ query }: { query: Query }) {
  const statements = useStatements(query);
  return (
    <Card title="Statements" subtitle="Trusted statements and account alerts." className="span-2">
      <QueryState query={statements} isEmpty={(rows) => rows.length === 0} empty="No statements for these filters.">
        {(rows) => (
          <div className="table-scroll">
            <table className="data-table">
              <thead>
                <tr>
                  <th scope="col">Received</th>
                  <th scope="col">Institution</th>
                  <th scope="col">Type</th>
                  <th scope="col">Period</th>
                  <th scope="col" className="num">
                    Amount
                  </th>
                </tr>
              </thead>
              <tbody>
                {rows.map((r) => (
                  <tr key={r.emailId}>
                    <td>{formatDateTime(r.receivedAt)}</td>
                    <td>{r.institution ?? '—'}</td>
                    <td>{r.type ?? '—'}</td>
                    <td>{r.period ?? '—'}</td>
                    <td className="num">{formatMoney(r.amountMinor, r.currency)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </QueryState>
    </Card>
  );
}

export function OverviewPage() {
  const { query } = useFilters();
  return (
    <div className="grid">
      <div className="span-2">
        <SummaryCards query={query} />
      </div>
      <PurchasesOverTime query={query} />
      <TopMerchants query={query} />
      <AdsBySender query={query} />
      <EducationByMonth query={query} />
      <Statements query={query} />
    </div>
  );
}
