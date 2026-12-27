import type { Schemas } from '../api/api';
import { apart, comparable, drawnAmount, rangeProblem, withoutEstimate } from './compare-dates';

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

  it('leaves a gap only where a line the total pays has no amount [EXP-07]', () => {
    type Point = Schemas['ComparisonPoint'];
    const point = (from: string, amounts: [string, string | null, string | null][]): Point => ({
      from,
      to: from,
      lines: amounts.map(([line, paymentSystem, allowed]) => ({
        line,
        paymentSystem,
        allowed,
        status: allowed === null ? 'unavailable' : 'available',
        reason: null,
        releases: [],
      })),
      totals: [],
    });
    const total = (paymentSystem: string, allowed: string | null) => ({
      paymentSystem,
      allowed,
      status: 'subtotal',
    });
    // The drug starts on the second day and line 3 never has an amount.
    const first = point('2026-06-30', [
      ['1', 'dmepos', '100.00'],
      ['2', null, null],
      ['3', null, null],
    ]);
    const second = point('2026-07-01', [
      ['1', 'dmepos', '110.00'],
      ['2', 'part-b-drugs', '30.00'],
      ['3', null, null],
    ]);
    const c = { points: [first, second] };
    expect(withoutEstimate(c)).toEqual(['3']);
    expect(comparable(c, first, total('dmepos', '100.00'))).toBe(true);
    expect(comparable(c, second, total('part-b-drugs', '30.00'))).toBe(true);
    // A second equipment line that only the second day prices leaves the first day out.
    const more = {
      points: [
        first,
        point('2026-07-01', [
          ['1', 'dmepos', '110.00'],
          ['2', 'dmepos', '5.00'],
        ]),
      ],
    };
    expect(comparable(more, first, total('dmepos', '100.00'))).toBe(false);
    // A line of no payment system that day leaves the claim's total out, and the equipment's own amount is still drawn.
    const none = { ...total('dmepos', '100.00'), allowed: null };
    expect(drawnAmount(c, first, none)).toBe('100.00');
    expect(drawnAmount(more, first, none)).toBeNull();
  });
});
