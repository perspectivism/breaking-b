import { when } from './when';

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
});
