import { changesOf, lasting, named, subjectOf } from './audit-words';

describe('audit words [ADM-08]', () => {
  it('lists only what changed, as it was and as it is now', () => {
    expect(
      changesOf(
        { bulkJobHours: 24, bounds: { extremeRatio: 10, extremeShare: 1 } },
        { bulkJobHours: 48, bounds: { extremeRatio: 10, extremeShare: 2 } },
      ),
    ).toEqual([
      { name: 'Bulk job hours', was: '24', now: '48' },
      { name: 'Bounds: extreme share', was: '1', now: '2' },
    ]);
  });

  it('says yes, no and nothing, and leaves identifiers out', () => {
    expect(changesOf(null, { autoPublish: true, apps: [], command: 'x', sha256: 'y' })).toEqual([
      { name: 'Auto publish', was: 'nothing', now: 'yes' },
    ]);
  });

  it('names settings in words and drops identifiers from subjects', () => {
    expect(named('roll_back')).toBe('Roll back');
    expect(subjectOf('dmepos 00000000-0000-7000-8000-000000000031')).toBe('dmepos');
  });
});

describe('what changed', () => {
  it('writes durations in words, and leaves out what only one side records [ADM-07]', () => {
    expect(lasting('12:00:00')).toBe('12 hours');
    expect(lasting('1.00:00:00')).toBe('1 day');
    expect(lasting('1.01:30:00')).toBe('1 day 1 hour 30 minutes');
    expect(changesOf({ checkEvery: '12:00:00' }, { checkEvery: '1.00:00:00' })).toEqual([
      { name: 'Check every', was: '12 hours', now: '1 day' },
    ]);
    expect(changesOf({ status: 'held' }, { action: 'retry' })).toEqual([
      { name: 'Action', was: 'nothing', now: 'retry' },
    ]);
    // As the server records a kept release: the new value holds only identifiers.
    expect(changesOf({ status: 'published' }, { command: 'x', sha256: null })).toEqual([]);
    expect(changesOf({ mode: 'download' }, null)).toEqual([
      { name: 'Mode', was: 'download', now: 'nothing' },
    ]);
  });
});
