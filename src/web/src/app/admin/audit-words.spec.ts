import { changesOf, named, subjectOf } from './audit-words';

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
