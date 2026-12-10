import { nextUtcDay, when } from './when';

describe('when', () => {
  it('writes a timestamp for people, with its time zone [ADM-06]', () => {
    expect(when('2026-12-09T14:05:00Z', 'UTC')).toBe('Dec 9, 2026, 2:05 PM UTC');
    expect(when('2026-12-09T14:05:00.123+00:00', 'UTC')).toBe('Dec 9, 2026, 2:05 PM UTC');
  });

  it('gives nothing for a missing or unreadable value', () => {
    expect(when(undefined)).toBe('');
    expect(when(null)).toBe('');
    expect(when('not a time')).toBe('');
  });

  it("finds the next AI usage day reset, shown in the reader's time zone [ADM-11]", () => {
    expect(nextUtcDay(new Date('2026-12-09T23:59:59Z'))).toBe('2026-12-10T00:00:00.000Z');
    expect(nextUtcDay(new Date('2026-12-31T00:00:00Z'))).toBe('2027-01-01T00:00:00.000Z');
    expect(when(nextUtcDay(new Date('2026-12-09T14:05:00Z')), 'America/New_York')).toBe(
      'Dec 9, 2026, 7:00 PM EST',
    );
  });
});
