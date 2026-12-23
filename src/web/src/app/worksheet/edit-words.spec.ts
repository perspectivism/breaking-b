import { describe, expect, it } from 'vitest';
import { andList, fieldChanges, fieldNames, sameLines } from './edit-words';
import { emptyWorksheet, newLine } from './model';

describe('edit words [WS-06]', () => {
  it('names the worksheet fields an Undo changed, the MIPS percent included', () => {
    const before = { ...emptyWorksheet, mipsPercent: '2' };
    expect(fieldChanges(before, emptyWorksheet)).toEqual(['MIPS percent']);
  });

  it('groups one line’s fields after its number', () => {
    const line = newLine({ code: 'E0100', modifiers: ['NU'], units: '1' });
    const before = { ...emptyWorksheet, lines: [line] };
    const after = {
      ...emptyWorksheet,
      lines: [{ ...line, code: 'J0739', modifiers: [], units: '1' }],
    };
    expect(fieldChanges(before, after)).toEqual(['line 1 code and modifiers']);
  });

  it('names a chosen web rate', () => {
    const line = newLine({ code: 'E0100' });
    const before = { ...emptyWorksheet, lines: [line] };
    const after = { ...emptyWorksheet, lines: [{ ...line, rateFinding: 'finding-1' }] };
    expect(fieldChanges(before, after)).toEqual(['line 1 chosen web rate']);
  });

  it('names the payment system chosen for a typed rate', () => {
    const line = newLine({ code: 'E0105', suppliedRate: '12.5', rateSystem: 'dmepos' });
    const before = { ...emptyWorksheet, lines: [line] };
    const after = { ...emptyWorksheet, lines: [{ ...line, rateSystem: '' }] };
    expect(fieldChanges(before, after)).toEqual(['line 1 payment system for your rate']);
  });

  it('says lists and field names as a sentence does', () => {
    expect(andList(['1'])).toBe('1');
    expect(andList(['1', '2', '3'])).toBe('1, 2 and 3');
    expect(fieldNames(['Charge'])).toBe('a Charge field');
    expect(fieldNames(['Charge', 'Rental month'])).toBe('Charge and Rental month fields');
  });

  it('tells whether two worksheets hold the same lines in order', () => {
    const [a, b] = [newLine(), newLine()];
    expect(sameLines([a, b], [a, b])).toBe(true);
    expect(sameLines([a, b], [b, a])).toBe(false);
  });
});
