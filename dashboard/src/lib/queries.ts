import { useQuery } from '@tanstack/react-query';
import { apiGet, type Query } from '../api/client';
import type {
  AccountsDto,
  AppSettingsDto,
  CategoryDto,
  CategoryMonth,
  CategorySetupDto,
  BackupsDto,
  DayTotal,
  EmailPage,
  MerchantTotal,
  MonthTotal,
  ReviewPage,
  ReviewReasonCount,
  RuleDto,
  RuleStatsDto,
  TrustedSenderDto,
  ClassificationSettingsDto,
  RunDto,
  SenderCount,
  StatementItem,
  SummaryDto,
} from '../api/types';

/** Every data query key starts with "data", so a finished run can refresh them all at once. */
const stat = <T>(name: string, query: Query) =>
  ({ queryKey: ['data', name, query], queryFn: ({ signal }: { signal: AbortSignal }) => apiGet<T>(`/api/stats/${name}`, query, signal) }) as const;

export const useSummary = (q: Query) => useQuery(stat<SummaryDto>('summary', q));
export const usePurchasesByDay = (q: Query, enabled = true) => useQuery({ ...stat<DayTotal[]>('purchases-by-day', q), enabled });
export const usePurchasesByMonth = (q: Query, enabled = true) => useQuery({ ...stat<MonthTotal[]>('purchases-by-month', q), enabled });
/** Every merchant, ranked per currency (no limit): the chart shows the top, the table pages through all. */
export const useTopMerchants = (q: Query, categoryId: number | undefined) => useQuery(stat<MerchantTotal[]>('top-merchants', { ...q, categoryId }));
/** Both need a category: the card's own pick (categoryId); disabled until there is one. Top senders returns every sender. */
export const useCategoryOverTime = (q: Query, categoryId: number | undefined) =>
  useQuery({ ...stat<CategoryMonth[]>('category-over-time', { ...q, categoryId }), enabled: categoryId !== undefined });
export const useTopSenders = (q: Query, categoryId: number | undefined) =>
  useQuery({ ...stat<SenderCount[]>('top-senders', { ...q, categoryId }), enabled: categoryId !== undefined });
export const useStatements = (q: Query) => useQuery(stat<StatementItem[]>('statements', q));

export const useEmails = (q: Query) =>
  useQuery({
    queryKey: ['data', 'emails', q],
    queryFn: ({ signal }) => apiGet<EmailPage>('/api/emails', q, signal),
    placeholderData: (previous) => previous,
  });

export const useReviewQueue = (q: Query) =>
  useQuery({
    queryKey: ['data', 'review-queue', q],
    queryFn: ({ signal }) => apiGet<ReviewPage>('/api/review-queue', q, signal),
    placeholderData: (previous) => previous,
  });

export const useReviewReasons = (q: Query) =>
  useQuery({
    queryKey: ['data', 'review-reasons', q],
    queryFn: ({ signal }) => apiGet<ReviewReasonCount[]>('/api/review-queue/reasons', q, signal),
  });

/** Every category that is not deleted (active and archived), in display order. Under "data" so counts refresh. */
export const useCategories = () =>
  useQuery({ queryKey: ['data', 'categories'], queryFn: ({ signal }) => apiGet<CategoryDto[]>('/api/categories', undefined, signal) });

/** A category's rules. Under "data" so a change anywhere refreshes them. */
export const useRules = (categoryId: number) =>
  useQuery({ queryKey: ['data', 'rules', categoryId], queryFn: ({ signal }) => apiGet<RuleDto[]>(`/api/categories/${categoryId}/rules`, undefined, signal) });

/** How often each rule fired, and rules vs LLM per category (last 30 days). */
export const useRuleStats = () =>
  useQuery({ queryKey: ['data', 'rule-stats'], queryFn: ({ signal }) => apiGet<RuleStatsDto>('/api/rules/stats', undefined, signal) });

export const useTrustedSenders = () =>
  useQuery({ queryKey: ['data', 'trusted-senders'], queryFn: ({ signal }) => apiGet<TrustedSenderDto[]>('/api/trusted-senders', undefined, signal) });

export const useClassificationSettings = () =>
  useQuery({
    queryKey: ['data', 'classification-settings'],
    queryFn: ({ signal }) => apiGet<ClassificationSettingsDto>('/api/classification-settings', undefined, signal),
  });

/** First-start choice and whether runs can start (need a category besides Other). */
export const useCategorySetup = () =>
  useQuery({ queryKey: ['data', 'category-setup'], queryFn: ({ signal }) => apiGet<CategorySetupDto>('/api/categories/setup', undefined, signal) });

export const useRuns = () =>
  useQuery({ queryKey: ['data', 'runs'], queryFn: ({ signal }) => apiGet<RunDto[]>('/api/runs', { limit: 50 }, signal) });

/** App settings (time zone). They never change while the app runs. */
export const useAppSettings = () =>
  useQuery({
    queryKey: ['settings'],
    queryFn: ({ signal }) => apiGet<AppSettingsDto>('/api/settings', undefined, signal),
    staleTime: Infinity,
    retry: false,
  });

/** Mailboxes and whether Run now can start. Under "data", so a finished run refreshes it (last read, expiry). */
export const useAccounts = () =>
  useQuery({ queryKey: ['data', 'accounts'], queryFn: ({ signal }) => apiGet<AccountsDto>('/api/accounts', undefined, signal) });

/** How often the backup list is refreshed while a backup (possibly started from another tab) is in progress. */
export const BACKUP_POLL_MS = 2000;

/**
 * Backups in the backup folder (Runs page). Under "data", so a finished run refreshes it too. Polls while a backup is
 * in progress, so one started elsewhere re-enables the button when it ends.
 */
export const useBackups = () =>
  useQuery({
    queryKey: ['data', 'backups'],
    queryFn: ({ signal }) => apiGet<BackupsDto>('/api/backups', undefined, signal),
    refetchInterval: (query) => (query.state.data?.inProgress ? BACKUP_POLL_MS : false),
  });
