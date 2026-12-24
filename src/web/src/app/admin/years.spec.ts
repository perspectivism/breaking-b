import { yearChoices, yearsHint, yearsText } from './years';

describe('the earlier years to load', () => {
  it('names the years [ADM-03] [ING-22]', () => {
    expect([0, 1, 2, 3].map((years) => yearsText(years, 2026))).toEqual([
      'None',
      '2025',
      '2024 and 2025',
      '2023 to 2025',
    ]);
  });

  it('says what has no prices before the first full year, and only then [ADM-03]', () => {
    expect(yearsHint(1, 2026)).toContain('Before 2026, only ambulance');
    expect(yearsHint(0, 2026)).not.toContain('Before 2026');
    expect(yearsHint(1, 2027)).not.toContain('Before 2026');
  });

  it('keeps a saved value outside the choices', () => {
    expect(yearChoices(5)).toEqual([0, 1, 2, 3, 5]);
  });
});
