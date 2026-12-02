import type { components } from './schema';

type S = components['schemas'];

export type SummaryDto = S['SummaryDto'];
export type DayTotal = S['DayTotal'];
export type MonthTotal = S['MonthTotal'];
export type MerchantTotal = S['MerchantTotal'];
export type CategoryMonth = S['CategoryMonth'];
export type SenderCount = S['SenderCount'];
export type StatementItem = S['StatementItem'];
export type EmailPage = S['EmailPage'];
export type EmailListItem = S['EmailListItem'];
export type ReviewPage = S['ReviewPage'];
export type ReviewItem = S['ReviewItem'];
export type ReviewRequest = S['ReviewRequest'];
export type RunDto = S['RunDto'];
export type RunAccepted = S['RunAccepted'];
export type RunConflict = S['RunConflict'];
export type RunStatus = S['RunStatus'];
export type CategoryDto = S['CategoryDto'];
export type CategoryRequest = S['CategoryRequest'];
export type CategorySetupDto = S['CategorySetupDto'];
export type ExtractionType = S['ExtractionType'];
export type ReviewReasonCount = S['ReviewReasonCount'];
export type ReviewStatus = S['ReviewStatus'];
export type AppSettingsDto = S['AppSettingsDto'];
export type AccountsDto = S['AccountsDto'];
export type MailAccountDto = S['MailAccountDto'];
export type MailProviderDto = S['MailProviderDto'];
export type AccountStatus = S['AccountStatus'];
export type RunAccountDto = S['RunAccountDto'];
export type AccountUpdate = S['AccountUpdate'];

export const EXTRACTION_TYPES: ExtractionType[] = ['None', 'Purchase', 'Statement'];
export const CURRENCIES = ['COP', 'USD'] as const;
export type Currency = (typeof CURRENCIES)[number];
export const REVIEW_STATUSES: ReviewStatus[] = ['NotRequired', 'Pending', 'Approved', 'Corrected', 'Rejected'];
