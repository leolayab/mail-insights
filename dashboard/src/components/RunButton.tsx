import { useEffect, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiError, apiGet, request } from '../api/client';
import type { RunAccepted, RunConflict, RunDto } from '../api/types';

export const POLL_MS = 2000;

const isActive = (run?: RunDto) => run?.status === 'Queued' || run?.status === 'Running';

/**
 * "Run now": POST /api/runs, then poll GET /api/runs/{id} every 2 s until it finishes. On 409 it follows the run
 * that is already active. On load it also picks up a run that is still active (e.g. after a page reload).
 * When the run ends, every data query is refreshed and a short summary is shown.
 */
export function RunButton() {
  const queryClient = useQueryClient();
  const [runId, setRunId] = useState<string | null>(null);
  const [finished, setFinished] = useState<RunDto | null>(null);
  const [startError, setStartError] = useState<string | null>(null);

  const latest = useQuery({
    queryKey: ['latest-run'],
    queryFn: ({ signal }) => apiGet<RunDto[]>('/api/runs', { limit: 1 }, signal),
    staleTime: Infinity,
  });

  useEffect(() => {
    const run = latest.data?.[0];
    if (run && isActive(run)) setRunId((current) => current ?? run.id);
  }, [latest.data]);

  const progress = useQuery({
    queryKey: ['run', runId],
    queryFn: ({ signal }) => apiGet<RunDto>(`/api/runs/${runId}`, undefined, signal),
    enabled: runId !== null,
    refetchInterval: (query) => (isActive(query.state.data) || !query.state.data ? POLL_MS : false),
  });

  useEffect(() => {
    const run = progress.data;
    if (run && runId === run.id && !isActive(run)) {
      setFinished(run);
      setRunId(null);
      void queryClient.invalidateQueries({ queryKey: ['data'] });
    }
  }, [progress.data, runId, queryClient]);

  const start = useMutation({
    mutationFn: async () => {
      try {
        const accepted = await request<RunAccepted>('POST', '/api/runs');
        return accepted.id;
      } catch (error) {
        if (error instanceof ApiError && error.status === 409) return (error.body as RunConflict).activeRunId;
        throw error;
      }
    },
    onMutate: () => {
      setFinished(null);
      setStartError(null);
    },
    onSuccess: (id) => setRunId(id),
    onError: (error) => setStartError(error instanceof Error ? error.message : 'Could not start the run.'),
  });

  const active = runId !== null || start.isPending;
  const run = progress.data && progress.data.id === runId ? progress.data : undefined;

  return (
    <div className="run-now">
      <button type="button" className="button button-primary" onClick={() => start.mutate()} disabled={active} aria-busy={active}>
        {active ? 'Running…' : 'Run now'}
      </button>
      <div className="run-status" role="status" aria-live="polite">
        {active && (
          <span>
            {run ? (
              <>
                {run.status === 'Queued' ? 'Queued' : 'Processing'}: {run.emailsProcessed} of {run.emailsRead} emails · rules {run.byRules} · LLM{' '}
                {run.byLlm}
              </>
            ) : (
              'Starting…'
            )}
          </span>
        )}
        {!active && finished?.status === 'Completed' && (
          <span className="run-done">
            Done: {finished.emailsProcessed} new email{finished.emailsProcessed === 1 ? '' : 's'}, {finished.inReview} sent to review.
          </span>
        )}
        {!active && finished?.status === 'Failed' && <span className="run-failed">Run failed: {finished.errorMessage ?? 'unknown error'}</span>}
        {!active && startError && <span className="run-failed">{startError}</span>}
      </div>
    </div>
  );
}
