import type { Schemas } from '../api/api';
import {
  checkName,
  columnsText,
  consequence,
  heldDetail,
  heldNext,
  heldWhy,
  waitingText,
  withKept,
} from './releases-page';

describe('layout change', () => {
  it('names each column with its type when known [ING-14]', () => {
    expect(columnsText(['GPCI', 'Extra'], { GPCI: 'number' })).toBe('GPCI (number), Extra');
    expect(columnsText([], {})).toBe('none');
  });
});

describe('a release acted on', () => {
  const rows = (...ids: string[]) => ids.map((id) => ({ id })) as Schemas['AdminRelease'][];
  const kept = (id: string, after: string | null) => ({ release: rows(id)[0], after });
  const order = (list: readonly { id: string }[]) => list.map((r) => r.id).join('');

  it('stays after the row it stood after, once the list no longer holds it [ADM-04]', () => {
    expect(order(withKept(rows('a', 'c'), [kept('b', 'a')]))).toBe('abc');
    expect(order(withKept(rows('b', 'c'), [kept('a', null)]))).toBe('abc');
    // Two in a row, and one the list holds again.
    expect(order(withKept(rows('a', 'd'), [kept('b', 'a'), kept('c', 'b')]))).toBe('abcd');
    expect(order(withKept(rows('a', 'b'), [kept('b', 'a')]))).toBe('ab');
  });
});

describe('release decisions', () => {
  it('says what a rollback does to the dates the release covers [ADM-04]', () => {
    expect(consequence('roll_back', { from: '2026-01-01', to: '2026-12-31' })).toContain(
      'Dates of service 2026-01-01 to 2026-12-31 use the release before it, or cannot be priced',
    );
    expect(consequence('roll_back', { from: '2026-01-01', to: null })).toContain(
      'Dates of service 2026-01-01 and later use',
    );
    // Many files end in the year 9999, which is no date to show.
    expect(consequence('roll_back', { from: '2026-01-01', to: '9999-12-30' })).toContain(
      'Dates of service 2026-01-01 and later use',
    );
    expect(consequence('reject', { from: null, to: null })).toContain(
      'never price from this release',
    );
  });

  it('names a waiting decision in plain words [ADM-04]', () => {
    expect(waitingText('roll_back')).toBe('Rollback waits for the next data check');
    expect(waitingText('import')).toBe('The file you supplied waits for the next data check');
  });
});

describe('held releases', () => {
  it('tells a file that never arrived from one that cannot be read [ING-14]', () => {
    const missing = { status: 'held', heldReason: 'file', sha256: null };
    const unreadable = { ...missing, sha256: 'a'.repeat(64) };
    expect(heldWhy(missing)).toBe('The file could not be downloaded');
    expect(heldWhy(unreadable)).toBe('The file was downloaded but could not be read');
    expect(heldNext(missing)).toContain('tries again at every data check');
    expect(heldNext(unreadable)).not.toContain('tries again');
    expect(heldNext({ ...missing, status: 'published' })).toBe('');
  });

  it('says what went wrong and what to do in plain words [ING-14]', () => {
    const unlicensed = 'a.txt has no rows that are kept without a license.';
    expect(heldDetail(unlicensed)).toContain('no license covered it');
    expect(
      heldNext({ status: 'held', heldReason: 'file', sha256: 'a', heldDetail: unlicensed }),
    ).toContain('choose Retry');
    expect(heldDetail('The archive has no file named like x.')).toContain('changed the names');
    expect(heldDetail('Two files fill rate_pfs.')).toBe('Two files fill rate_pfs.');
    expect(heldNext({ status: 'held', heldReason: 'validation', sha256: 'a' })).toContain(
      'approve',
    );
  });

  it('names a check in words', () => {
    expect(checkName('ipps_outmigration: rows')).toBe('Rows added and removed, ipps outmigration');
    expect(checkName('dates')).toBe('Dates covered');
    expect(checkName('something else')).toBe('Something else');
  });
});
