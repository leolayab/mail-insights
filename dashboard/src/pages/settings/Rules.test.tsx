import { afterEach, describe, expect, it, vi } from 'vitest';
import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { RulesPanel } from './Rules';
import { RulePreviewCard } from './RulePreview';
import { BackupPanel, ThresholdsPanel, TrustedSendersPanel } from './Panels';
import { RuleSuggestion } from '../ReviewQueue';
import { DEMO_CATEGORIES, json, mockFetch, renderWithProviders } from '../../test/utils';
import type { CategoryLookup } from '../../lib/categories';
import type { CategoryDto } from '../../api/types';

afterEach(() => vi.unstubAllGlobals());

const purchases = DEMO_CATEGORIES[2]! as CategoryDto;
const rule = (patch: Record<string, unknown> = {}) => ({
  id: 7, categoryId: 4, type: 'SenderDomain', value: 'tienda.example', weight: 3, isExclusion: false, isActive: true, note: null,
  createdAt: '2026-12-01T00:00:00Z', updatedAt: '2026-12-01T00:00:00Z', ...patch,
});
const stats = { since: '2026-11-01T00:00:00Z', rules: [{ ruleId: 7, categoryId: 4, count: 12 }], categories: [{ categoryId: 4, emails: 10, byRules: 6, byLlm: 4, byRulesPercent: 60, byLlmPercent: 40 }] };
const bodyOf = (init?: RequestInit) => JSON.parse(String(init?.body));

describe('Rules of a category', () => {
  it('lists rules with weight, exclusion and fired count, and the rules vs AI share', async () => {
    mockFetch({ 'GET /api/categories/4/rules': () => json([rule(), rule({ id: 8, type: 'BodyContains', value: 'newsletter', isExclusion: true, weight: 2 })]), 'GET /api/rules/stats': () => json(stats) });
    renderWithProviders(<RulesPanel category={purchases} onClose={() => undefined} />);

    const rows = within(await screen.findByRole('table')).getAllByRole('row').slice(1);
    expect(rows[0]).toHaveTextContent('Sender domain');
    expect(rows[0]).toHaveTextContent('tienda.example');
    expect(rows[0]).toHaveTextContent('+3');
    expect(rows[0]).toHaveTextContent('12');
    expect(rows[1]).toHaveTextContent('−2');
    expect(await screen.findByText(/60% of its emails decided by rules/)).toBeInTheDocument();
  });

  it('adds a rule and shows the invalid regex message from the API', async () => {
    const fetch = mockFetch({
      'GET /api/categories/4/rules': () => json([]),
      'GET /api/rules/stats': () => json(stats),
      'POST /api/categories/4/rules': () => json({ title: 'One or more validation errors occurred.', errors: { value: ['Invalid regular expression: Not enough )'] } }, 400),
    });
    const user = userEvent.setup();
    renderWithProviders(<RulesPanel category={purchases} onClose={() => undefined} />);

    await user.click(await screen.findByRole('button', { name: 'Add rule' }));
    const form = screen.getByRole('form', { name: 'New rule' });
    await user.selectOptions(within(form).getByLabelText('Type'), 'SubjectRegex');
    await user.type(within(form).getByLabelText('Value'), '(bad');
    await user.click(within(form).getByLabelText(/Exclusion/));
    await user.click(within(form).getByRole('button', { name: 'Add rule' }));

    expect(await within(form).findByRole('alert')).toHaveTextContent('Invalid regular expression');
    const post = fetch.mock.calls.find(([, init]) => init?.method === 'POST');
    expect(bodyOf(post![1])).toMatchObject({ type: 'SubjectRegex', value: '(bad', weight: 2, isExclusion: true, isActive: true });
  });
});

describe('Test rules', () => {
  it('shows which emails rules would decide and which changed', async () => {
    mockFetch({
      'POST /api/rules/preview': () =>
        json({
          runId: 'r1', requested: 2, skipped: 0,
          items: [
            { emailId: 'a', receivedAt: '2026-11-30T10:00:00Z', fromAddress: 'x@tienda.example', subject: 'Pedido 1', rulesCategoryId: 4, confidence: 1, matchedRuleIds: [7], suspicious: false, previousCategoryId: 1, previousSource: 'Llm', changed: true },
            { emailId: 'b', receivedAt: '2026-11-30T09:00:00Z', fromAddress: 'y@friend.example', subject: 'Hola', rulesCategoryId: null, confidence: 0, matchedRuleIds: [], suspicious: false, previousCategoryId: 1, previousSource: 'Llm', changed: false },
          ],
        }),
    });
    const user = userEvent.setup();
    renderWithProviders(<RulePreviewCard />);

    await user.click(screen.getByRole('button', { name: 'Test rules' }));
    expect(await screen.findByText('2 emails tested, 1 decided by rules, 1 changed.')).toBeInTheDocument();
    await user.click(screen.getByRole('tab', { name: 'Changed since last time' }));
    const rows = within(screen.getByRole('table')).getAllByRole('row').slice(1);
    expect(rows).toHaveLength(1);
    expect(rows[0]).toHaveTextContent('Pedido 1');
    expect(rows[0]).toHaveTextContent('Purchases');
  });
});

describe('Trusted senders, thresholds and backup', () => {
  it('adds a trusted sender', async () => {
    const fetch = mockFetch({ 'GET /api/trusted-senders': () => json([]), 'POST /api/trusted-senders': () => json({ id: 1, domain: 'bank.example', organizationName: 'Bank', kind: 'Bank' }, 201) });
    const user = userEvent.setup();
    renderWithProviders(<TrustedSendersPanel />);

    await user.click(await screen.findByRole('button', { name: 'Add trusted sender' }));
    const form = screen.getByRole('form', { name: 'New trusted sender' });
    await user.type(within(form).getByLabelText('Domain'), 'bank.example');
    await user.type(within(form).getByLabelText('Organization'), 'Bank');
    await user.selectOptions(within(form).getByLabelText('Kind'), 'Bank');
    await user.click(within(form).getByRole('button', { name: 'Add trusted sender' }));

    const post = fetch.mock.calls.find(([, init]) => init?.method === 'POST');
    expect(bodyOf(post![1])).toEqual({ domain: 'bank.example', organizationName: 'Bank', kind: 'Bank' });
  });

  it('saves thresholds and shows validation errors', async () => {
    mockFetch({
      'GET /api/classification-settings': () => json({ minConfidence: 0.85, minMargin: 0.2, minEvidence: 3 }),
      'PUT /api/classification-settings': () => json({ title: 'One or more validation errors occurred.', errors: { minMargin: ['Must be greater than 0 and less than the minimum confidence.'] } }, 400),
    });
    const user = userEvent.setup();
    renderWithProviders(<ThresholdsPanel />);

    const margin = await screen.findByLabelText('Minimum margin');
    await user.clear(margin);
    await user.type(margin, '0.9');
    await user.click(screen.getByRole('button', { name: 'Save thresholds' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('less than the minimum confidence');
  });

  it('warns that the backup is personal and imports in the chosen mode', async () => {
    const fetch = mockFetch({
      'POST /api/config/import': () =>
        json({ categoriesCreated: 1, categoriesUpdated: 4, categoriesArchived: 0, categoriesDeleted: 0, rulesCreated: 3, rulesUpdated: 0, rulesDeleted: 0, trustedSendersCreated: 1, trustedSendersUpdated: 0, trustedSendersDeleted: 0, settingsUpdated: true }),
    });
    const user = userEvent.setup();
    renderWithProviders(<BackupPanel />);

    expect(screen.getByRole('note')).toHaveTextContent('personal configuration');
    const file = new File(['{"format":"mailinsights-config","version":1}'], 'mine.mailinsights-config.json', { type: 'application/json' });
    await user.upload(screen.getByLabelText('File'), file);
    await user.click(screen.getByLabelText(/Replace:/));
    await user.click(screen.getByRole('button', { name: 'Import' }));

    expect(await screen.findByText(/3 rules created/)).toBeInTheDocument();
    const post = fetch.mock.calls.find(([, init]) => init?.method === 'POST');
    expect(new URL(String(post![0]), 'http://x').searchParams.get('mode')).toBe('replace');
    expect(bodyOf(post![1])).toEqual({ format: 'mailinsights-config', version: 1 });
  });
});

describe('Rule suggestion after a review correction', () => {
  const lookup = { nameOf: () => 'Advertising' } as unknown as CategoryLookup;
  const suggestion = { categoryId: 2, type: 'SenderDomain' as const, value: 'promo.example', weight: 3 };

  it('creates exactly the suggested rule when accepted', async () => {
    const fetch = mockFetch({ 'POST /api/categories/2/rules': () => json(rule({ id: 9, categoryId: 2, value: 'promo.example' }), 201) });
    const onClose = vi.fn();
    const user = userEvent.setup();
    renderWithProviders(<RuleSuggestion suggestion={suggestion} lookup={lookup} onClose={onClose} />);

    expect(screen.getByRole('status')).toHaveTextContent('Always classify sender promo.example as Advertising?');
    await user.click(screen.getByRole('button', { name: 'Create rule' }));

    await vi.waitFor(() => expect(onClose).toHaveBeenCalled());
    const posts = fetch.mock.calls.filter(([, init]) => init?.method === 'POST');
    expect(posts).toHaveLength(1);
    expect(bodyOf(posts[0]![1])).toMatchObject({ type: 'SenderDomain', value: 'promo.example', weight: 3 });
  });

  it('creates nothing when declined', async () => {
    const fetch = mockFetch({});
    const onClose = vi.fn();
    const user = userEvent.setup();
    renderWithProviders(<RuleSuggestion suggestion={suggestion} lookup={lookup} onClose={onClose} />);

    await user.click(screen.getByRole('button', { name: 'No thanks' }));

    expect(onClose).toHaveBeenCalled();
    expect(fetch.mock.calls.some(([, init]) => init?.method === 'POST')).toBe(false);
  });
});
