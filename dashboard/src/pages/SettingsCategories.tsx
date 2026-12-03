import { useState, type FormEvent } from 'react';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { request } from '../api/client';
import { EXTRACTION_TYPES, type CategoryDto, type CategoryRequest, type ExtractionType } from '../api/types';
import { Card } from '../components/Card';
import { QueryState } from '../components/States';
import { formatCount } from '../lib/format';
import { useCategories } from '../lib/queries';
import { RulePreviewCard } from './settings/RulePreview';
import { RulesPanel } from './settings/Rules';

const DESCRIPTION_MIN = 20;
const DESCRIPTION_MAX = 500;
const NAME_MAX = 50;

const EXTRACTION_LABEL: Record<ExtractionType, string> = {
  None: 'None (count only)',
  Purchase: 'Purchase (merchant, total, order)',
  Statement: 'Statement (account statements and alerts)',
};

function useCategoryWrite<T>(fn: (arg: T) => Promise<unknown>) {
  const queryClient = useQueryClient();
  return useMutation({ mutationFn: fn, onSuccess: () => queryClient.invalidateQueries({ queryKey: ['data'] }) });
}

function CategoryForm({ category, onDone, onCancel }: { category?: CategoryDto; onDone: () => void; onCancel: () => void }) {
  const [description, setDescription] = useState(category?.description ?? '');
  const system = category?.isSystem ?? false;
  const save = useCategoryWrite((body: CategoryRequest) =>
    category ? request<CategoryDto>('PUT', `/api/categories/${category.id}`, { body }) : request<CategoryDto>('POST', '/api/categories', { body }),
  );

  const submit = (e: FormEvent<HTMLFormElement>) => {
    e.preventDefault();
    const form = new FormData(e.currentTarget);
    const body: CategoryRequest = {
      name: system ? null : String(form.get('name') ?? ''),
      description,
      color: String(form.get('color') ?? ''),
      extractionType: system ? null : (String(form.get('extractionType')) as ExtractionType),
    };
    save.mutate(body, { onSuccess: onDone });
  };

  const length = description.trim().length;
  return (
    <form className="category-form" onSubmit={submit} aria-label={category ? `Edit ${category.name}` : 'New category'}>
      <label>
        <span>Name</span>
        <input name="name" defaultValue={category?.name ?? ''} maxLength={NAME_MAX} required disabled={system} />
      </label>
      <div className="wide field">
        <label htmlFor="category-description">Description</label>
        <textarea
          id="category-description"
          name="description"
          value={description}
          onChange={(e) => setDescription(e.target.value)}
          maxLength={DESCRIPTION_MAX}
          rows={3}
          required
          aria-describedby="description-hint"
        />
        <span id="description-hint" className="hint">
          The description is what the AI reads to decide whether an email belongs here. Say what belongs and what does not (for
          example: “Course activity for me: enrollments, grades, certificates. A course advertisement is not this.”). {length}/
          {DESCRIPTION_MAX}
          {length < DESCRIPTION_MIN && `, at least ${DESCRIPTION_MIN}`}.
        </span>
      </div>
      <label>
        <span>Color</span>
        <input name="color" type="color" defaultValue={category?.color ?? '#0891b2'} />
      </label>
      <label>
        <span>Extraction</span>
        <select name="extractionType" defaultValue={category?.extractionType ?? 'None'} disabled={system}>
          {EXTRACTION_TYPES.map((t) => (
            <option key={t} value={t}>
              {EXTRACTION_LABEL[t]}
            </option>
          ))}
        </select>
      </label>
      <div className="actions">
        <button type="submit" className="button button-primary button-small" disabled={save.isPending}>
          {category ? 'Save' : 'Create category'}
        </button>
        <button type="button" className="button button-ghost button-small" onClick={onCancel}>
          Cancel
        </button>
      </div>
      {save.isError && (
        <p className="error-text" role="alert">
          {save.error instanceof Error ? save.error.message : 'Could not save the category.'}
        </p>
      )}
    </form>
  );
}

function CategoriesCard() {
  const categories = useCategories();
  const [editing, setEditing] = useState<number | 'new' | null>(null);
  const [rulesOf, setRulesOf] = useState<number | null>(null);
  const reorder = useCategoryWrite((ids: number[]) => request<CategoryDto[]>('PUT', '/api/categories/order', { body: { ids } }));
  const archive = useCategoryWrite((c: CategoryDto) => request<CategoryDto>('POST', `/api/categories/${c.id}/${c.isActive ? 'archive' : 'restore'}`));
  const remove = useCategoryWrite((c: CategoryDto) => request<void>('DELETE', `/api/categories/${c.id}`));
  const error = reorder.error ?? archive.error ?? remove.error;

  const move = (list: CategoryDto[], index: number, delta: number) => {
    const ids = list.map((c) => c.id);
    const target = index + delta;
    [ids[index], ids[target]] = [ids[target]!, ids[index]!];
    reorder.mutate(ids);
  };

  return (
    <Card
      title="Categories"
      subtitle="Yours only, stored in your database. The AI chooses among the active ones, in this order, by reading their descriptions."
    >
      <p className="hint">
        Archive a category to stop using it: its history is kept. A category without emails can be deleted. Other is the fallback and is
        always active.
      </p>
      <QueryState query={categories} isEmpty={() => false}>
        {(list) => (
          <>
            <div className="table-scroll">
              <table className="data-table categories-table">
                <thead>
                  <tr>
                    <th scope="col">Order</th>
                    <th scope="col">Category</th>
                    <th scope="col">Description</th>
                    <th scope="col">Extraction</th>
                    <th scope="col">Status</th>
                    <th scope="col" className="num">
                      Emails
                    </th>
                    <th scope="col">Actions</th>
                  </tr>
                </thead>
                <tbody>
                  {list.map((c, i) =>
                    editing === c.id ? (
                      <tr key={c.id}>
                        <td colSpan={7}>
                          <CategoryForm category={c} onDone={() => setEditing(null)} onCancel={() => setEditing(null)} />
                        </td>
                      </tr>
                    ) : (
                      <tr key={c.id} className={c.isActive ? undefined : 'archived'}>
                        <td className="nowrap">
                          <button
                            type="button"
                            className="icon-button"
                            aria-label={`Move ${c.name} up`}
                            disabled={i === 0 || reorder.isPending}
                            onClick={() => move(list, i, -1)}
                          >
                            ↑
                          </button>
                          <button
                            type="button"
                            className="icon-button"
                            aria-label={`Move ${c.name} down`}
                            disabled={i === list.length - 1 || reorder.isPending}
                            onClick={() => move(list, i, 1)}
                          >
                            ↓
                          </button>
                        </td>
                        <td className="nowrap">
                          <span className="category-badge">
                            <span className="swatch" style={{ background: c.color }} aria-hidden="true" />
                            <strong>{c.name}</strong>
                          </span>
                          {c.isSystem && (
                            <span className="badge" title="System category: cannot be renamed, archived or deleted">
                              🔒 system
                            </span>
                          )}
                        </td>
                        <td className="description" title={c.description}>
                          {c.description}
                        </td>
                        <td className="nowrap">{c.extractionType}</td>
                        <td>
                          <span className={`badge ${c.isActive ? 'badge-run-completed' : ''}`}>{c.isActive ? 'Active' : 'Archived'}</span>
                        </td>
                        <td className="num">{formatCount(c.classificationCount)}</td>
                        <td className="nowrap">
                          <button type="button" className="button button-small" onClick={() => setEditing(c.id)}>
                            Edit
                          </button>{' '}
                          <button
                            type="button"
                            className="button button-small"
                            aria-pressed={rulesOf === c.id}
                            aria-label={`Rules of ${c.name}`}
                            onClick={() => setRulesOf(rulesOf === c.id ? null : c.id)}
                          >
                            Rules
                          </button>{' '}
                          {!c.isSystem && (
                            <button type="button" className="button button-small" disabled={archive.isPending} onClick={() => archive.mutate(c)}>
                              {c.isActive ? 'Archive' : 'Restore'}
                            </button>
                          )}{' '}
                          {!c.isSystem && c.classificationCount === 0 && (
                            <button
                              type="button"
                              className="button button-small button-danger"
                              disabled={remove.isPending}
                              onClick={() => {
                                if (window.confirm(`Delete the category “${c.name}”? It has no emails.`)) remove.mutate(c);
                              }}
                            >
                              Delete
                            </button>
                          )}
                        </td>
                      </tr>
                    ),
                  )}
                </tbody>
              </table>
            </div>
            {rulesOf !== null && list.some((c) => c.id === rulesOf) && (
              // Keyed by category: switching categories discards any open editor of the previous one.
              <RulesPanel key={rulesOf} category={list.find((c) => c.id === rulesOf)!} onClose={() => setRulesOf(null)} />
            )}
            {editing === 'new' ? (
              <CategoryForm onDone={() => setEditing(null)} onCancel={() => setEditing(null)} />
            ) : (
              <button type="button" className="button" onClick={() => setEditing('new')}>
                New category
              </button>
            )}
          </>
        )}
      </QueryState>
      {error && (
        <p className="error-text" role="alert">
          {error instanceof Error ? error.message : 'Could not save the change.'}
        </p>
      )}
    </Card>
  );
}

/** Settings › Categories: the categories (with their rules) and "Test rules". */
export function CategoriesPanel() {
  return (
    <div className="stack">
      <CategoriesCard />
      <RulePreviewCard />
    </div>
  );
}
