import { describe, expect, it } from 'vitest';
import { rentalMonth } from './rental-month';

const stimulator = 'dmepos.tens-rental';
const pump = 'dmepos.nutrition';

describe('rentalMonth', () => {
  it('offers the months that pay the same as one choice [WS-02]', () => {
    expect(rentalMonth('', ['RR']).choices.map((c) => c.name)).toEqual([
      'Months 1 to 3',
      'Months 4 to 13',
      'After month 13',
    ]);
    expect(['', '1', '3', '4', '13', '14', '40'].map((m) => rentalMonth(m, ['RR']).chosen)).toEqual(
      [null, '1', '1', '4', '4', '14', '14'],
    );
    expect(['1', '2', '3', '9'].map((m) => rentalMonth(m, ['RR'], stimulator).chosen)).toEqual([
      '1',
      '2',
      '3',
      '3',
    ]);
  });

  it('asks nothing a month modifier says [WS-02]', () => {
    const said = (month: string, modifier: string, rule?: string) =>
      rentalMonth(month, ['RR', modifier], rule).said;
    expect(said('', 'KH')).toBe('1, from modifier KH');
    expect(said('', 'ki')).toBe('2 or 3, from modifier KI');
    expect(said('', 'KJ')).toBe('4 to 13, from modifier KJ');
    // Months 1 to 3 is one choice, whichever of them the modifier marks.
    expect(said('1', 'KI')).toBe('2 or 3, from modifier KI');
    expect(said('6', 'KJ')).toBe('4 to 13, from modifier KJ');
    // After month 13 says more than KJ.
    expect(rentalMonth('14', ['RR', 'KJ'])).toMatchObject({ said: null, conflict: null });
    // A nerve stimulator's second month is paid and its third is not.
    expect(said('', 'KH', stimulator)).toBe('1, from modifier KH');
    expect(said('', 'KI', stimulator)).toBeNull();
    expect(rentalMonth('', ['RR', 'KH', 'KJ'])).toMatchObject({ said: null, conflict: null });
  });

  it('asks only whether a nutrition pump is past its 15 months [WS-02]', () => {
    expect(rentalMonth('', ['RR'], pump).choices.map((c) => c.name)).toEqual([
      'Months 1 to 15',
      'After month 15',
    ]);
    expect(['1', '15', '16'].map((m) => rentalMonth(m, ['RR'], pump).chosen)).toEqual([
      '1',
      '1',
      '16',
    ]);
    expect(rentalMonth('', ['RR', 'KJ'], pump).said).toBe('4 to 15, from modifier KJ');
    expect(rentalMonth('1', ['RR', 'KJ'], pump).said).toBe('4 to 15, from modifier KJ');
    expect(rentalMonth('16', ['RR', 'KJ'], pump)).toMatchObject({ said: null, conflict: null });
    expect(rentalMonth('16', ['RR', 'KH'], pump).conflict).toBe(
      'KH means month 1. Change the rental month or the modifier.',
    );
  });

  it('says what to do where the month and the modifier disagree [WS-02]', () => {
    const conflict = (month: string, modifier: string, rule?: string) =>
      rentalMonth(month, ['RR', modifier], rule).conflict;
    expect(conflict('1', 'KJ')).toBe(
      'KJ means month 4 to 13. Change the rental month or the modifier.',
    );
    expect(conflict('4', 'KH')).toBe('KH means month 1. Change the rental month or the modifier.');
    expect(conflict('14', 'KI')).toBe(
      'KI means month 2 or 3. Change the rental month or the modifier.',
    );
    expect(conflict('1', 'KI', stimulator)).toContain('KI means month 2 or 3.');
    expect(conflict('2', 'KI', stimulator)).toBeNull();
  });
});
