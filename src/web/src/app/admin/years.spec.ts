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

  it('says what each choice loads [ADM-03] [ING-22]', () => {
    expect(yearsHint(0, 2026)).toMatch(/^Prices load from 2026 on\. .*choose 2025/);
    expect(yearsHint(1, 2026)).toMatch(/^Prices for 2025 load after this year’s/);
    expect(yearsHint(2, 2026)).toMatch(/^Prices for 2024 and 2025 load .*need only 2025/);
    expect(yearsHint(3, 2026)).toMatch(/^Prices for 2023 to 2025 load .*need only 2025/);
  });

  it('offers only years with prices, up to three back, and keeps a saved value outside them', () => {
    expect(yearChoices(1, 2026)).toEqual([0, 1]);
    expect(yearChoices(1, 2027)).toEqual([0, 1, 2]);
    expect(yearChoices(1, 2030)).toEqual([0, 1, 2, 3]);
    expect(yearChoices(2, 2026)).toEqual([0, 1, 2]);
  });
});
