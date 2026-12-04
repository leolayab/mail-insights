import { useMutation, useQueryClient } from '@tanstack/react-query';
import { request } from '../api/client';
import type { CategorySetupDto } from '../api/types';
import { useCategorySetup } from '../lib/queries';

/**
 * First start: only the system category Other exists and no choice was made yet. Nothing is created until the
 * person picks one of the two options.
 */
export function CategorySetupPrompt() {
  const setup = useCategorySetup();
  const queryClient = useQueryClient();
  const choose = useMutation({
    mutationFn: (mode: 'Empty' | 'Template') => request<CategorySetupDto>('POST', '/api/categories/setup', { body: { mode } }),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: ['data'] }),
  });

  if (!setup.data?.required) return null;
  return (
    <section className="card setup-prompt" role="dialog" aria-labelledby="setup-title" aria-describedby="setup-text">
      <h2 id="setup-title">How do you want to start your categories?</h2>
      <p id="setup-text" className="hint">
        Categories are yours and live only in your database. The AI reads each category's description to decide where an email belongs.
        Nothing is created until you choose.
      </p>
      <div className="actions">
        <button type="button" className="button button-primary" disabled={choose.isPending} onClick={() => choose.mutate('Template')}>
          Start from template
        </button>
        <button type="button" className="button" disabled={choose.isPending} onClick={() => choose.mutate('Empty')}>
          Start empty
        </button>
      </div>
      <p className="secondary-text">
        Template: Advertising, Education, Purchases, Financial and Other, with generic descriptions and no rules. You can edit, archive or
        reorder them later. Start empty: only Other; create at least one category before running.
      </p>
      {choose.isError && (
        <p className="error-text" role="alert">
          {choose.error instanceof Error ? choose.error.message : 'Could not save the choice.'}
        </p>
      )}
    </section>
  );
}
