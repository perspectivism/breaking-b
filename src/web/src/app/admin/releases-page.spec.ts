import { columnsText, consequence, waitingText } from './releases-page';

describe('layout change', () => {
  it('names each column with its type when known [ING-14]', () => {
    expect(columnsText(['GPCI', 'Extra'], { GPCI: 'number' })).toBe('GPCI (number), Extra');
    expect(columnsText([], {})).toBe('none');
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
    expect(consequence('reject', { from: null, to: null })).toContain(
      'never price from this release',
    );
  });

  it('names a waiting decision in plain words [ADM-04]', () => {
    expect(waitingText('roll_back')).toBe('Rollback waits for the next data check');
    expect(waitingText('import')).toBe('The file you supplied waits for the next data check');
  });
});
