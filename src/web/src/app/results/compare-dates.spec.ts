import { rangeProblem } from './compare-dates';

describe('compare dates', () => {
  it('takes the ranges the server takes, on or after From and under ten years [EXP-07]', () => {
    const message = 'A range starts on or before its last day and spans at most ten years.';
    expect(rangeProblem('2026-01-01', '2026-01-01')).toBeNull();
    expect(rangeProblem('2016-01-01', '2025-12-31')).toBeNull();
    // 3,653 days apart, which the server refuses (History.LongestRange).
    expect(rangeProblem('2016-01-01', '2026-01-01')).toBe(message);
    expect(rangeProblem('2026-02-01', '2026-01-01')).toBe(message);
    expect(rangeProblem('', '2026-01-01')).toBeNull();
  });
});
