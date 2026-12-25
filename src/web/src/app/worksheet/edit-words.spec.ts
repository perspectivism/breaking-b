import { describe, expect, it } from 'vitest';
import { andList, fieldNames } from './edit-words';

describe('edit words [WS-06]', () => {
  it('says lists and field names as a sentence does', () => {
    expect(andList(['1'])).toBe('1');
    expect(andList(['1', '2', '3'])).toBe('1, 2 and 3');
    expect(fieldNames(['Charge'])).toBe('a Charge field');
    expect(fieldNames(['Charge', 'Rental month'])).toBe('Charge and Rental month fields');
  });
});
