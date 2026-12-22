import { durationOf, hoursOf } from './duration';

describe('durations', () => {
  it('reads the API’s durations in hours [ADM-03]', () => {
    expect(hoursOf('1.00:00:00')).toBe(24);
    expect(hoursOf('06:00:00')).toBe(6);
    expect(hoursOf('2.03:30:00')).toBe(51.5);
    expect(hoursOf(undefined)).toBe(24);
  });

  it('writes hours as the API reads a duration', () => {
    expect(durationOf(24)).toBe('1.00:00:00');
    expect(durationOf(6)).toBe('06:00:00');
    expect(durationOf(744)).toBe('31.00:00:00');
    // The API takes a fraction of an hour, so the screens do too.
    expect(durationOf(1.5)).toBe('01:30:00');
    expect(durationOf(51.5)).toBe('2.03:30:00');
  });
});
