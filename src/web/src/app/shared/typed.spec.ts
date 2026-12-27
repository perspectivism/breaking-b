import { type Kind, cleaned, takes } from './typed';

/** What a field holds after each key of the text is pressed at its end. */
function typing(kind: Kind, keys: string): string {
  return Array.from(keys).reduce(
    (text, key) => (takes(kind, text, key, text.length, text.length) ? text + key : text),
    '',
  );
}

describe('a number typed key by key [DSN-09]', () => {
  it('takes no letter and no second decimal point in an amount', () => {
    expect(typing('money', '12a5.5.0')).toBe('125.50');
    expect(typing('money', '$1,234.50')).toBe('$1,234.50');
    expect(typing('money', '1$2-3')).toBe('123');
    expect(typing('money', '.5')).toBe('.5');
  });

  it('takes what each other kind can hold', () => {
    expect(typing('units', '1e.5.2')).toBe('1.52');
    expect(typing('whole', '1x2-')).toBe('12');
    expect(typing('percent', '-2.2-5%')).toBe('-2.25');
    expect(typing('zip', '53140-1234x')).toBe('53140-1234');
  });

  it('takes a separator that would make another number if it were left out, for the check to name', () => {
    expect(typing('units', '2,5')).toBe('2,5');
    expect(typing('whole', '3.5')).toBe('3.5');
    expect(typing('percent', '2,5')).toBe('2,5');
  });

  it('takes no space, which would hold back every digit after it', () => {
    expect(typing('money', '1 25')).toBe('125');
  });

  it('takes a key by the text it would leave, not only what is at the end', () => {
    expect(takes('money', '12.50', '.', 0, 5)).toBe(true);
    expect(takes('money', '12.50', '.', 1, 1)).toBe(false);
  });

  it('lets a wrong paste be corrected', () => {
    expect(takes('money', '1.2.5', '7', 5, 5)).toBe(true);
    expect(takes('money', '1.2.5', 'x', 5, 5)).toBe(false);
  });
});

describe('a pasted number [DSN-09]', () => {
  it.each<[Kind, string, string]>([
    ['money', ' $1,234.50\n', '1234.50'],
    ['money', 'USD 125.50', '125.50'],
    ['money', '125.50 USD', '125.50'],
    ['units', '1,000', '1000'],
    ['percent', '−2.25%', '-2.25'],
    ['percent', '-2.25 %', '-2.25'],
    ['zip', '53140 1234', '53140-1234'],
    ['zip', '\u00a053140\u200b', '53140'],
    ['whole', ' 3 ', '3'],
  ])('loses what cannot change it: %s %j', (kind, pasted, text) => {
    expect(cleaned(kind, pasted)).toBe(text);
  });

  it.each<[Kind, string]>([
    ['money', '12O.50'],
    ['money', '1,50'],
    ['money', '0,500'],
    ['money', '1.234,50'],
    ['money', '(125.50)'],
    ['units', '1,0000'],
    ['percent', '2.5.1'],
  ])('stays as it is where that would be a guess: %s %j', (kind, pasted) => {
    expect(cleaned(kind, pasted)).toBe(pasted);
  });
});
