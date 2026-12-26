import { apart, rangeProblem } from './compare-dates';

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

  it('names who is paid and which rate it is only where they tell amounts apart [PS-04]', () => {
    const hospital = { payee: 'facility', setting: null, qpStatus: null };
    const [office, facility] = ['nonFacility', 'facility'].map((setting) => ({
      payee: 'clinician',
      setting,
      qpStatus: null,
    }));
    expect(apart([facility], facility)).toEqual([]);
    expect(apart([hospital, facility], hospital)).toEqual(['paid to the hospital']);
    expect(apart([hospital, facility], facility)).toEqual(['paid to the clinician']);
    // On another line than the hospital's, whose it is still has to be said.
    expect(apart([hospital, facility], facility, [facility])).toEqual(['paid to the clinician']);
    const [first, second] = [office, facility].map((o) => apart([office, facility], o));
    expect([first.length, second.length]).toEqual([1, 1]);
    expect(first).not.toEqual(second);
  });
});
