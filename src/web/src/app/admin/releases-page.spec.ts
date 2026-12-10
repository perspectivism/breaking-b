import { columnsText } from './releases-page';

describe('layout change', () => {
  it('names each column with its type when known [ING-14]', () => {
    expect(columnsText(['GPCI', 'Extra'], { GPCI: 'number' })).toBe('GPCI (number), Extra');
    expect(columnsText([], {})).toBe('none');
  });
});
