import { afterEach, describe, expect, it, vi } from 'vitest';
import { screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { FilterBar } from '../components/FilterBar';
import { mockFetch, renderWithProviders } from '../test/utils';
import { rangeFor, readFilters, toQuery, todayIn } from './filters';

const search = () => new URLSearchParams(screen.getByTestId('location').textContent ?? '');

afterEach(() => vi.unstubAllGlobals());

describe('filter state in the URL', () => {
  it('writes category, currency and sender to the query string and resets paging', async () => {
    mockFetch({});
    const user = userEvent.setup();
    renderWithProviders(<FilterBar />, { route: '/?page=3' });

    await screen.findByRole('option', { name: 'Purchases' });
    await user.selectOptions(screen.getByLabelText('Category'), 'Purchases');
    await user.selectOptions(screen.getByLabelText('Currency'), 'USD');
    await user.type(screen.getByLabelText('Sender'), 'tienda.example{Enter}');

    const params = search();
    expect(params.get('categoryId')).toBe('4');
    expect(params.get('currency')).toBe('USD');
    expect(params.get('sender')).toBe('tienda.example');
    expect(params.has('page')).toBe(false);
  });

  it('restores the filters from the URL', async () => {
    mockFetch({});
    renderWithProviders(<FilterBar />, { route: '/?preset=custom&from=2026-08-01&to=2026-08-31&categoryId=3' });
    await screen.findByRole('option', { name: 'Education' });

    expect(screen.getByLabelText('Dates')).toHaveValue('custom');
    expect(screen.getByLabelText('From')).toHaveValue('2026-08-01');
    expect(screen.getByLabelText('To')).toHaveValue('2026-08-31');
    expect(screen.getByLabelText('Category')).toHaveValue('3');
  });

  it('choosing a preset drops custom dates; All time removes the preset', async () => {
    mockFetch({});
    const user = userEvent.setup();
    renderWithProviders(<FilterBar />, { route: '/?preset=custom&from=2026-08-01&to=2026-08-31' });

    await user.selectOptions(screen.getByLabelText('Dates'), '7d');
    expect(search().get('preset')).toBe('7d');
    expect(search().has('from')).toBe(false);

    await user.selectOptions(screen.getByLabelText('Dates'), 'all');
    expect(search().has('preset')).toBe(false);
  });

  it('ignores values the API would reject', () => {
    const filters = readFilters(new URLSearchParams('categoryId=Spam&currency=EUR&from=yesterday&preset=forever'));
    expect(filters).toEqual({ preset: 'all', from: undefined, to: undefined, categoryId: undefined, sender: undefined, currency: undefined });
    expect(readFilters(new URLSearchParams('categoryId=0')).categoryId).toBeUndefined();
  });

  it('turns presets into date ranges from the app date', () => {
    const today = '2026-11-19';
    expect(rangeFor('today', today)).toEqual({ from: '2026-11-19', to: '2026-11-19' });
    expect(rangeFor('7d', today)).toEqual({ from: '2026-11-13', to: '2026-11-19' });
    expect(rangeFor('7d', '2026-03-03')).toEqual({ from: '2026-02-25', to: '2026-03-03' });
    expect(rangeFor('month', today)).toEqual({ from: '2026-11-01', to: '2026-11-19' });
    expect(rangeFor('all', today)).toEqual({});
    expect(toQuery({ preset: 'month', currency: 'COP' }, today)).toEqual({ from: '2026-11-01', to: '2026-11-19', categoryId: undefined, sender: undefined, currency: 'COP' });
  });

  it("uses the app time zone for today, not the browser's", () => {
    const instant = new Date('2026-11-20T01:00:00Z');
    expect(todayIn('America/Bogota', instant)).toBe('2026-11-19');
    expect(todayIn('UTC', instant)).toBe('2026-11-20');
    expect(todayIn('Asia/Tokyo', new Date('2026-11-19T16:00:00Z'))).toBe('2026-11-20');
  });

  it('falls back to the browser zone for an unknown zone', () => {
    expect(todayIn('Not/AZone', new Date('2026-11-20T01:00:00Z'))).toMatch(/^2026-11-(19|20)$/);
  });
});
