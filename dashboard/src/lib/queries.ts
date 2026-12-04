import { useQuery } from '@tanstack/react-query';
import { apiGet, type Query } from '../api/client';
import type {
  AccountsDto,
  AppSettingsDto,
  BackupsDto,
  DayTotal,
  EducationMonth,
  EmailPage,
  MerchantTotal,
  MonthTotal,
  ReviewPage,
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
export const useTopMerchants = (q: Query) => useQuery(stat<MerchantTotal[]>('top-merchants', { ...q, limit: 5 }));
export const useEducationByMonth = (q: Query) => useQuery(stat<EducationMonth[]>('education-by-month', q));
export const useAdsBySender = (q: Query) => useQuery(stat<SenderCount[]>('ads-by-sender', { ...q, limit: 10 }));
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

/** Backups in the backup folder (Runs page). Under "data", so a finished run refreshes it too. */
export const useBackups = () =>
  useQuery({ queryKey: ['data', 'backups'], queryFn: ({ signal }) => apiGet<BackupsDto>('/api/backups', undefined, signal) });
