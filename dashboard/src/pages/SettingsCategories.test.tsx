import { afterEach, describe, expect, it, vi } from 'vitest';
import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { CategoriesPanel } from './SettingsCategories';
import { CategorySetupPrompt } from '../components/CategorySetup';
import { RunButton } from '../components/RunButton';
import { DEMO_CATEGORIES, json, mockFetch, renderWithProviders } from '../test/utils';

afterEach(() => vi.unstubAllGlobals());

const bodyOf = (init?: RequestInit) => JSON.parse(String(init?.body));

describe('Settings › Categories', () => {
  it('lists categories with extraction, status and counts; the system category is locked', async () => {
    mockFetch({});
    renderWithProviders(<CategoriesPanel />);

    const table = await screen.findByRole('table');
    const rows = within(table).getAllByRole('row').slice(1);
    expect(rows.map((r) => within(r).getAllByRole('cell')[1]!.textContent)).toEqual(['Advertising', 'Education', 'Purchases', 'Financial', 'Other🔒 system']);
    const other = rows[4]!;
    expect(within(other).queryByRole('button', { name: 'Archive' })).toBeNull();
    expect(within(other).queryByRole('button', { name: 'Delete' })).toBeNull();
    expect(within(rows[2]!).getByText('Purchase')).toBeInTheDocument();
  });

  it('creates a category; the form explains that the AI reads the description', async () => {
    const fetch = mockFetch({ 'POST /api/categories': () => json(DEMO_CATEGORIES[0], 201) });
    const user = userEvent.setup();
    renderWithProviders(<CategoriesPanel />);

    await user.click(await screen.findByRole('button', { name: 'New category' }));
    const form = screen.getByRole('form', { name: 'New category' });
    expect(within(form).getByText(/what the AI reads/)).toBeInTheDocument();
    await user.type(within(form).getByLabelText('Name'), 'Bills');
    await user.type(within(form).getByLabelText('Description'), 'Utility bills: water, power and gas. Not bank statements.');
    await user.selectOptions(within(form).getByLabelText('Extraction'), 'Purchase');
    await user.click(within(form).getByRole('button', { name: 'Create category' }));

    const post = fetch.mock.calls.find(([, init]) => init?.method === 'POST');
    expect(bodyOf(post![1])).toMatchObject({ name: 'Bills', description: 'Utility bills: water, power and gas. Not bank statements.', extractionType: 'Purchase' });
  });

  it('shows the API validation message', async () => {
    mockFetch({
      'POST /api/categories': () => json({ title: 'One or more validation errors occurred.', errors: { name: ['Another category already has this name.'] } }, 400),
    });
    const user = userEvent.setup();
    renderWithProviders(<CategoriesPanel />);

    await user.click(await screen.findByRole('button', { name: 'New category' }));
    const form = screen.getByRole('form', { name: 'New category' });
    await user.type(within(form).getByLabelText('Name'), 'Purchases');
    await user.type(within(form).getByLabelText('Description'), 'Another purchases category description.');
    await user.click(within(form).getByRole('button', { name: 'Create category' }));

    expect(await within(form).findByRole('alert')).toHaveTextContent('Another category already has this name.');
  });

  it('reorders with the arrows by sending every id', async () => {
    const fetch = mockFetch({ 'PUT /api/categories/order': () => json(DEMO_CATEGORIES) });
    const user = userEvent.setup();
    renderWithProviders(<CategoriesPanel />);

    await user.click(await screen.findByRole('button', { name: 'Move Education up' }));

    const put = fetch.mock.calls.find(([, init]) => init?.method === 'PUT');
    expect(bodyOf(put![1])).toEqual({ ids: [3, 2, 4, 5, 1] });
  });

  it('archives and restores', async () => {
    const fetch = mockFetch({
      'GET /api/categories': () => json(DEMO_CATEGORIES.map((c) => (c.id === 3 ? { ...c, isActive: false, classificationCount: 4 } : c))),
      'POST /api/categories/2/archive': () => json(DEMO_CATEGORIES[0]),
      'POST /api/categories/3/restore': () => json(DEMO_CATEGORIES[1]),
    });
    const user = userEvent.setup();
    renderWithProviders(<CategoriesPanel />);

    const rows = within(await screen.findByRole('table')).getAllByRole('row');
    const education = rows.find((r) => r.textContent?.includes('Education'))!;
    expect(within(education).getByText('Archived')).toBeInTheDocument();
    expect(within(education).queryByRole('button', { name: 'Delete' })).toBeNull();
    await user.click(within(education).getByRole('button', { name: 'Restore' }));
    await user.click(within(rows.find((r) => r.textContent?.includes('Advertising'))!).getByRole('button', { name: 'Archive' }));

    const posts = fetch.mock.calls.filter(([, init]) => init?.method === 'POST').map(([u]) => String(u));
    expect(posts).toEqual(['/api/categories/3/restore', '/api/categories/2/archive']);
  });
});

describe('First start', () => {
  it('asks how to start and creates nothing until a choice is made', async () => {
    const fetch = mockFetch({
      'GET /api/categories/setup': () => json({ required: true, choice: null, canRun: false }),
      'POST /api/categories/setup': () => json({ required: false, choice: 'Template', canRun: true }),
    });
    const user = userEvent.setup();
    renderWithProviders(<CategorySetupPrompt />);

    const dialog = await screen.findByRole('dialog', { name: 'How do you want to start your categories?' });
    expect(fetch.mock.calls.some(([, init]) => init?.method === 'POST')).toBe(false);

    await user.click(within(dialog).getByRole('button', { name: 'Start from template' }));

    const post = fetch.mock.calls.find(([, init]) => init?.method === 'POST');
    expect(bodyOf(post![1])).toEqual({ mode: 'Template' });
  });

  it('is hidden once a choice exists', async () => {
    mockFetch({});
    renderWithProviders(<CategorySetupPrompt />);

    await new Promise((r) => setTimeout(r, 20));
    expect(screen.queryByRole('dialog')).toBeNull();
  });

  it('Run now is off while Other is the only active category', async () => {
    mockFetch({ 'GET /api/categories/setup': () => json({ required: false, choice: 'Empty', canRun: false }) });
    renderWithProviders(<RunButton />);

    expect(await screen.findByText(/Create at least one active category besides Other/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Run now' })).toBeDisabled();
  });
});

describe('Rules panel', () => {
  it('switching to another category closes an open New rule form', async () => {
    mockFetch({ 'GET /api/categories/2/rules': () => json([]), 'GET /api/categories/3/rules': () => json([]), 'GET /api/rules/stats': () => json({ since: '2026-11-01T00:00:00Z', rules: [], categories: [] }) });
    const user = userEvent.setup();
    renderWithProviders(<CategoriesPanel />);

    await user.click(await screen.findByRole('button', { name: 'Rules of Advertising' }));
    await user.click(await screen.findByRole('button', { name: 'Add rule' }));
    await user.type(screen.getByRole('form', { name: 'New rule' }).querySelector('input[name="value"]')!, 'oferta');

    await user.click(screen.getByRole('button', { name: 'Rules of Education' }));

    expect(await screen.findByRole('region', { name: 'Rules of Education' })).toBeInTheDocument();
    expect(screen.queryByRole('form', { name: 'New rule' })).toBeNull();
  });
});
