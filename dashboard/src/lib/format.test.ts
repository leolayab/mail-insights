import { describe, expect, it } from 'vitest';
import { formatMoney, formatMoneyCompact } from './format';

const normalize = (s: string) => s.replace(/\s/g, ' ');

describe('formatMoney', () => {
  it('formats COP with es-CO and no decimals (amounts arrive in minor units)', () => {
    expect(normalize(formatMoney(125_000_000, 'COP'))).toBe('$ 1.250.000');
    expect(normalize(formatMoney(8_990_050, 'COP'))).toBe('$ 89.901');
  });

  it('formats USD with en-US and two decimals', () => {
    expect(formatMoney(125_000, 'USD')).toBe('$1,250.00');
    expect(formatMoney(4_599, 'USD')).toBe('$45.99');
  });

  it('shows a dash when the amount or currency is missing', () => {
    expect(formatMoney(null, 'COP')).toBe('—');
    expect(formatMoney(100, null)).toBe('—');
  });

  it('never mixes formats between currencies', () => {
    expect(formatMoney(100_00, 'COP')).not.toContain(',');
    expect(formatMoney(100_00, 'USD')).toContain('.00');
  });

  it('compacts axis ticks per currency', () => {
    expect(formatMoneyCompact(150_000, 'USD')).toBe('$1.5K');
    expect(normalize(formatMoneyCompact(125_000_000, 'COP'))).toMatch(/^\$\s?1,3\s?M/);
  });
});
