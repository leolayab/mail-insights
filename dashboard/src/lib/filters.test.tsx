import { describe, expect, it } from 'vitest';
import { screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { FilterBar } from '../components/FilterBar';
import { renderWithProviders } from '../test/utils';
import { rangeFor, readFilters, toQuery } from './filters';

const search = () => new URLSearchParams(screen.getByTestId('location').textContent ?? '');

describe('filter state in the URL', () => {
  it('writes category, currency and sender to the query string and resets paging', async () => {
    const user = userEvent.setup();
    renderWithProviders(<FilterBar />, { route: '/?page=3' });

    await user.selectOptions(screen.getByLabelText('Category'), 'Purchases');
    await user.selectOptions(screen.getByLabelText('Currency'), 'USD');
    await user.type(screen.getByLabelText('Sender'), 'tienda.example{Enter}');

    const params = search();
    expect(params.get('category')).toBe('Purchases');
    expect(params.get('currency')).toBe('USD');
    expect(params.get('sender')).toBe('tienda.example');
    expect(params.has('page')).toBe(false);
  });

  it('restores the filters from the URL', () => {
    renderWithProviders(<FilterBar />, { route: '/?preset=custom&from=2026-08-01&to=2026-08-31&category=Education' });

    expect(screen.getByLabelText('Dates')).toHaveValue('custom');
    expect(screen.getByLabelText('From')).toHaveValue('2026-08-01');
    expect(screen.getByLabelText('To')).toHaveValue('2026-08-31');
    expect(screen.getByLabelText('Category')).toHaveValue('Education');
  });

  it('choosing a preset drops custom dates; All time removes the preset', async () => {
    const user = userEvent.setup();
    renderWithProviders(<FilterBar />, { route: '/?preset=custom&from=2026-08-01&to=2026-08-31' });

    await user.selectOptions(screen.getByLabelText('Dates'), '7d');
    expect(search().get('preset')).toBe('7d');
    expect(search().has('from')).toBe(false);

    await user.selectOptions(screen.getByLabelText('Dates'), 'all');
    expect(search().has('preset')).toBe(false);
  });

  it('ignores values the API would reject', () => {
    const filters = readFilters(new URLSearchParams('category=Spam&currency=EUR&from=yesterday&preset=forever'));
    expect(filters).toEqual({ preset: 'all', from: undefined, to: undefined, category: undefined, sender: undefined, currency: undefined });
  });

  it('turns presets into date ranges', () => {
    const today = new Date(2026, 10, 19);
    expect(rangeFor('today', today)).toEqual({ from: '2026-11-19', to: '2026-11-19' });
    expect(rangeFor('7d', today)).toEqual({ from: '2026-11-13', to: '2026-11-19' });
    expect(rangeFor('month', today)).toEqual({ from: '2026-11-01', to: '2026-11-19' });
    expect(rangeFor('all', today)).toEqual({});
    expect(toQuery({ preset: 'month', currency: 'COP' }, today)).toEqual({ from: '2026-11-01', to: '2026-11-19', category: undefined, sender: undefined, currency: 'COP' });
  });
});
