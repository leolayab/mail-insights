import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiError, apiGet, request } from '../api/client';
import type { RunAccepted, RunConflict, RunDto } from '../api/types';

export const POLL_MS = 2000;

export type StartKind = 'new-emails' | 'reprocess-review';

const START_PATH: Record<StartKind, string> = {
  'new-emails': '/api/runs',
  'reprocess-review': '/api/runs/reprocess-review',
};

export const isActive = (run?: RunDto) => run?.status === 'Queued' || run?.status === 'Running';

interface RunTracker {
  /** The run being followed, while it is active. */
  run?: RunDto;
  /** True from the click until the followed run ends. */
  active: boolean;
  /** The last run this tab followed to the end. */
  finished: RunDto | null;
  startError: string | null;
  start: (kind: StartKind) => void;
}

const RunTrackerContext = createContext<RunTracker | null>(null);

/**
 * Follows one run at a time for the whole app: start it (POST; on 409 follow the active run), poll
 * GET /api/runs/{id} every 2 s, and when it ends refresh every data query. On load it picks up a run that is
 * still active (e.g. after a page reload or from another tab).
 */
export function RunTrackerProvider({ children }: { children: ReactNode }) {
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

  const mutation = useMutation({
    mutationFn: async (kind: StartKind) => {
      try {
        return (await request<RunAccepted>('POST', START_PATH[kind])).id;
      } catch (error) {
        // 409 with a run id: follow the active run. 409 without one (a backup is in progress): show the message.
        const activeRunId = error instanceof ApiError && error.status === 409 ? (error.body as Partial<RunConflict> | null)?.activeRunId : undefined;
        if (activeRunId) return activeRunId;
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

  const { mutate } = mutation;
  const start = useCallback((kind: StartKind) => mutate(kind), [mutate]);
  const active = runId !== null || mutation.isPending;
  const run = progress.data && progress.data.id === runId ? progress.data : undefined;

  const value = useMemo(() => ({ run, active, finished, startError, start }), [run, active, finished, startError, start]);
  return <RunTrackerContext.Provider value={value}>{children}</RunTrackerContext.Provider>;
}

export function useRunTracker(): RunTracker {
  const tracker = useContext(RunTrackerContext);
  if (!tracker) throw new Error('useRunTracker must be used inside RunTrackerProvider');
  return tracker;
}
