import { useMemo } from 'react';
import type { CategoryDto } from '../api/types';
import { useCategories } from './queries';

/** Fallback for an id the list does not have (yet): grey, named by id. Never a hard-coded category name. */
const UNKNOWN = '#6b7280';

export interface CategoryLookup {
  /** Every category that is not deleted, in display order. */
  all: CategoryDto[];
  /** Active only: what the classifier and the reviewer can choose. */
  active: CategoryDto[];
  byId: (id: number | null | undefined) => CategoryDto | undefined;
  nameOf: (id: number | null | undefined) => string;
  colorOf: (id: number | null | undefined) => string;
  isLoading: boolean;
}

/** Names and colors come from GET /api/categories, never from a list in the code. */
export function useCategoryLookup(): CategoryLookup {
  const query = useCategories();
  return useMemo(() => {
    const all = query.data ?? [];
    const map = new Map(all.map((c) => [c.id, c]));
    const byId = (id: number | null | undefined) => (id == null ? undefined : map.get(id));
    return {
      all,
      active: all.filter((c) => c.isActive),
      byId,
      nameOf: (id) => byId(id)?.name ?? (id == null ? '—' : `#${id}`),
      colorOf: (id) => byId(id)?.color ?? UNKNOWN,
      isLoading: query.isLoading,
    };
  }, [query.data, query.isLoading]);
}

/** A category name with its color swatch. */
export function CategoryBadge({ id, lookup }: { id: number; lookup: CategoryLookup }) {
  const category = lookup.byId(id);
  return (
    <span className="category-badge">
      <span className="swatch" style={{ background: lookup.colorOf(id) }} aria-hidden="true" />
      {lookup.nameOf(id)}
      {category && !category.isActive && <span className="secondary-text"> (archived)</span>}
    </span>
  );
}
