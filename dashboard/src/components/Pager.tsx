export const PAGE_SIZES = [5, 10, 20, 50, 100] as const;

/**
 * Previous / next with the position. With onPageSize, also a "Rows" select (PAGE_SIZES);
 * the parent goes back to page 1 when the size changes.
 */
export function Pager({
  page,
  pageSize,
  total,
  onPage,
  onPageSize,
}: {
  page: number;
  pageSize: number;
  total: number;
  onPage: (page: number) => void;
  onPageSize?: (size: number) => void;
}) {
  const pages = Math.max(1, Math.ceil(total / pageSize));
  return (
    <nav className="pager" aria-label="Pages">
      <button type="button" className="button button-small" onClick={() => onPage(page - 1)} disabled={page <= 1}>
        Previous
      </button>
      <span className="pager-position">
        Page {page} of {pages} · {total.toLocaleString()} total
        {onPageSize && (
          <label className="pager-size">
            <span>Rows</span>
            <select value={pageSize} onChange={(e) => onPageSize(Number(e.target.value))}>
              {PAGE_SIZES.map((s) => (
                <option key={s} value={s}>
                  {s}
                </option>
              ))}
            </select>
          </label>
        )}
      </span>
      <button type="button" className="button button-small" onClick={() => onPage(page + 1)} disabled={page >= pages}>
        Next
      </button>
    </nav>
  );
}
