import { useMutation, useQueryClient } from '@tanstack/react-query';

/** A settings write; on success every data query refreshes (rules, counts, stats, categories). */
export function useSettingsWrite<T, R = unknown>(fn: (arg: T) => Promise<R>) {
  const queryClient = useQueryClient();
  return useMutation({ mutationFn: fn, onSuccess: () => queryClient.invalidateQueries({ queryKey: ['data'] }) });
}

export const errorText = (error: unknown, fallback: string) => (error instanceof Error ? error.message : fallback);
