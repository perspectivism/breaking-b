import { gaps, spansText } from './spans';

describe('pricing date spans', () => {
  it('writes spans and names the days between them [ADM-06]', () => {
    const spans = [
      { from: '2025-01-01', to: '2025-03-31' },
      { from: '2025-07-01', to: '2025-07-01' },
      { from: '2025-07-02', to: '2026-12-31' },
    ];
    expect(spansText(spans)).toBe('2025-01-01 to 2025-03-31, 2025-07-01, 2025-07-02 to 2026-12-31');
    expect(gaps(spans)).toEqual([{ from: '2025-04-01', to: '2025-06-30' }]);
    expect(spansText([])).toBe('None');
    expect(
      gaps([
        { from: '2024-02-28', to: '2024-02-28' },
        { from: '2024-03-01', to: '2024-12-31' },
      ]),
    ).toEqual([{ from: '2024-02-29', to: '2024-02-29' }]);
  });
});
