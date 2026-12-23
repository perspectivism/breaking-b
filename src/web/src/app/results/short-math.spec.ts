import { describe, expect, it } from 'vitest';
import { type Step, type Token, brief, shortMath } from './short-math';

type In = readonly [name: string, value: string, format?: string, step?: number];

/** A step as the API sends it; an input with a step number comes from that step. */
function step(
  n: number,
  rule: string,
  operation: string,
  inputs: readonly In[],
  result: readonly [name: string, value: string],
  more: { cents?: boolean; case?: string } = {},
): Step {
  return {
    step: n,
    rule,
    operation,
    case: more.case ?? null,
    facts: [],
    formula: '',
    substituted: '',
    roundedToCents: more.cents ?? false,
    inputs: inputs.map(([name, value, format = 'dollars', from]) => ({
      name,
      value,
      format,
      source: from === undefined ? { kind: 'file' } : { kind: 'step', step: from },
    })),
    result: { name: result[0], value: result[1], format: 'dollars', source: { kind: 'step' } },
  };
}

const text = (tokens: readonly Token[]) =>
  tokens.map((t) => (typeof t === 'string' ? t : t.text)).join('');

// A hospital line, 22 steps in full, with made-up amounts.
const hospital: Step[] = [
  step(
    1,
    'wage',
    'multiply',
    [
      ['Rate', '100.00'],
      ['Labor share', '0.6', 'percent'],
    ],
    ['Labor portion', '60'],
  ),
  step(
    2,
    'wage',
    'multiply',
    [
      ['Labor portion', '60', 'dollars', 1],
      ['Wage index', '0.9', 'number'],
    ],
    ['Labor portion, adjusted', '54'],
  ),
  step(
    3,
    'wage',
    'multiply',
    [
      ['Rate', '100.00'],
      ['Other share', '0.4', 'percent'],
    ],
    ['Other portion', '40'],
  ),
  step(
    4,
    'wage',
    'add',
    [
      ['Labor portion, adjusted', '54', 'dollars', 2],
      ['Other portion', '40', 'dollars', 3],
    ],
    ['Wage-adjusted rate', '94'],
  ),
  step(
    5,
    'offset',
    'multiply',
    [
      ['Wage-adjusted rate', '94', 'dollars', 4],
      ['Offset ratio', '0.99512', 'number'],
    ],
    ['Rate after the offset', '93.54128'],
  ),
  step(
    6,
    'rate',
    'take',
    [['Rate after the offset', '93.54128', 'dollars', 5]],
    ['Rate for one unit', '93.54'],
    { cents: true },
  ),
  step(
    7,
    'rate',
    'multiply',
    [
      ['Rate for one unit', '93.54', 'dollars', 6],
      ['Units', '1', 'number'],
    ],
    ['Payment amount', '93.54'],
    { cents: true },
  ),
  step(
    8,
    'coinsurance',
    'multiply',
    [
      ['Payment amount', '93.54', 'dollars', 7],
      ['Coinsurance', '0.2', 'percent'],
    ],
    ['Coinsurance', '18.71'],
    { cents: true, case: 'met' },
  ),
  step(
    9,
    'cap',
    'lesserOf',
    [
      ['Coinsurance', '18.71', 'dollars', 8],
      ['Limit', '1736.00'],
    ],
    ['Coinsurance after its limit', '18.71'],
    { case: 'met' },
  ),
  step(
    10,
    'coinsurance',
    'take',
    [['Coinsurance after its limit', '18.71', 'dollars', 9]],
    ['Estimated patient responsibility', '18.71'],
    { case: 'met' },
  ),
  step(
    11,
    'coinsurance',
    'subtract',
    [
      ['Payment amount', '93.54', 'dollars', 7],
      ['Coinsurance after its limit', '18.71', 'dollars', 9],
    ],
    ['Medicare payment before sequestration', '74.83'],
    { case: 'met' },
  ),
  step(
    12,
    'sequestration',
    'multiply',
    [
      ['Medicare payment before sequestration', '74.83', 'dollars', 11],
      ['Sequestration', '0.02', 'percent'],
    ],
    ['Sequestration', '1.50'],
    { cents: true, case: 'met' },
  ),
  step(
    13,
    'sequestration',
    'subtract',
    [
      ['Medicare payment before sequestration', '74.83', 'dollars', 11],
      ['Sequestration', '1.50', 'dollars', 12],
    ],
    ['Estimated Medicare payment', '73.33'],
    { case: 'met' },
  ),
  step(
    14,
    'deductible',
    'lesserOf',
    [
      ['Payment amount', '93.54', 'dollars', 7],
      ['Remaining deductible', '283.00'],
    ],
    ['Deductible applied', '93.54'],
    { case: 'notMet' },
  ),
  step(
    15,
    'deductible',
    'subtract',
    [
      ['Remaining deductible', '283.00'],
      ['Deductible applied', '93.54', 'dollars', 14],
    ],
    ['Remaining deductible', '189.46'],
    { case: 'notMet' },
  ),
  step(
    16,
    'deductible',
    'subtract',
    [
      ['Payment amount', '93.54', 'dollars', 7],
      ['Deductible applied', '93.54', 'dollars', 14],
    ],
    ['After the deductible', '0.00'],
    { case: 'notMet' },
  ),
  step(
    17,
    'coinsurance',
    'multiply',
    [
      ['After the deductible', '0.00', 'dollars', 16],
      ['Coinsurance', '0.2', 'percent'],
    ],
    ['Coinsurance', '0.00'],
    { cents: true, case: 'notMet' },
  ),
  step(
    18,
    'cap',
    'lesserOf',
    [
      ['Coinsurance', '0.00', 'dollars', 17],
      ['Limit', '1736.00'],
    ],
    ['Coinsurance after its limit', '0.00'],
    { case: 'notMet' },
  ),
  step(
    19,
    'coinsurance',
    'add',
    [
      ['Deductible applied', '93.54', 'dollars', 14],
      ['Coinsurance after its limit', '0.00', 'dollars', 18],
    ],
    ['Estimated patient responsibility', '93.54'],
    { case: 'notMet' },
  ),
  step(
    20,
    'coinsurance',
    'subtract',
    [
      ['After the deductible', '0.00', 'dollars', 16],
      ['Coinsurance after its limit', '0.00', 'dollars', 18],
    ],
    ['Medicare payment before sequestration', '0.00'],
    { case: 'notMet' },
  ),
  step(
    21,
    'sequestration',
    'multiply',
    [
      ['Medicare payment before sequestration', '0.00', 'dollars', 20],
      ['Sequestration', '0.02', 'percent'],
    ],
    ['Sequestration', '0.00'],
    { cents: true, case: 'notMet' },
  ),
  step(
    22,
    'sequestration',
    'subtract',
    [
      ['Medicare payment before sequestration', '0.00', 'dollars', 20],
      ['Sequestration', '0.00', 'dollars', 21],
    ],
    ['Estimated Medicare payment', '0.00'],
    { case: 'notMet' },
  ),
];

describe('shortMath', () => {
  it('says 22 steps in eight equations, none of which changes nothing [EXP-01]', () => {
    const parts = shortMath(hospital);
    expect(parts.map((p) => p.title)).toEqual([
      'The amount Medicare allows',
      'If the deductible is met, the patient pays $18.71 and Medicare pays $73.33',
      'If none of the deductible is paid, the patient pays $93.54 and Medicare pays $0.00',
    ]);
    expect(
      parts.map((p) => p.equations.map((e) => `${e.name}: ${text(e.tokens)} = ${e.result}`)),
    ).toEqual([
      [
        'Wage-adjusted rate: $100.00 × 60% × 0.9 + $100.00 × 40% = $94.00',
        'Rate after the offset: $94.00 × 0.99512 = $93.54',
      ],
      [
        'Coinsurance: $93.54 × 20% = $18.71',
        'Medicare payment before sequestration: $93.54 − $18.71 = $74.83',
        'Sequestration: $74.83 × 2% = $1.50',
        'Estimated Medicare payment: $74.83 − $1.50 = $73.33',
      ],
      [
        'Deductible applied: lesser of $93.54 and $283.00 = $93.54',
        'After the deductible: $93.54 − $93.54 = $0.00',
      ],
    ]);
    expect(parts[0].equations[0].words).toBe(
      'Rate × Labor share × Wage index + Rate × Other share',
    );
  });

  it('keeps a limit that is reached, units above one and an amount used as published', () => {
    const capped = shortMath([
      step(1, 'a', 'take', [['Published amount', '100.00']], ['Amount for one unit', '100.00']),
      step(
        2,
        'b',
        'multiply',
        [
          ['Amount for one unit', '100.00', 'dollars', 1],
          ['Units', '2', 'number'],
        ],
        ['Fee schedule amount', '200.00'],
        { cents: true },
      ),
      step(
        3,
        'c',
        'lesserOf',
        [
          ['Fee schedule amount', '200.00', 'dollars', 2],
          ['Charge', '80.00'],
        ],
        ['Lesser of the two', '80.00'],
      ),
    ]);
    expect(capped[0].equations.map((e) => text(e.tokens))).toEqual([
      '$100.00 × 2',
      'lesser of $200.00 and $80.00',
    ]);
    const flat = shortMath([
      step(1, 'a', 'take', [['Published amount', '100.00']], ['Amount for one unit', '100.00']),
      step(
        2,
        'b',
        'multiply',
        [
          ['Amount for one unit', '100.00', 'dollars', 1],
          ['Units', '1', 'number'],
        ],
        ['Fee schedule amount', '100.00'],
        { cents: true },
      ),
    ]);
    expect(flat[0].equations.map((e) => `${e.name}: ${text(e.tokens)}`)).toEqual([
      'Fee schedule amount: $100.00',
    ]);
  });

  it('gives a published amount its source once, where it is first used', () => {
    const parts = shortMath([
      step(1, 'a', 'take', [['Published amount', '100.00']], ['Fee schedule amount', '100.00']),
      step(
        2,
        'c',
        'multiply',
        [
          ['Fee schedule amount', '100.00', 'dollars', 1],
          ['Coinsurance', '0.2', 'percent'],
        ],
        ['Coinsurance', '20.00'],
        { cents: true, case: 'met' },
      ),
      step(
        3,
        'c',
        'subtract',
        [
          ['Fee schedule amount', '100.00', 'dollars', 1],
          ['Coinsurance', '20.00', 'dollars', 2],
        ],
        ['Medicare payment', '80.00'],
        { case: 'met' },
      ),
    ]);
    const links = parts
      .flatMap((p) => p.equations.flatMap((e) => e.tokens))
      .filter((t) => typeof t !== 'string' && !t.derived);
    expect(links.map((t) => (typeof t === 'string' ? t : t.text))).toEqual(['$100.00', '20%']);
  });

  it('brackets a sum inside a product', () => {
    const [part] = shortMath([
      step(
        1,
        'a',
        'add',
        [
          ['Work', '1.5', 'number'],
          ['Expense', '2.5', 'number'],
        ],
        ['Units of value', '4'],
      ),
      step(
        2,
        'a',
        'multiply',
        [
          ['Units of value', '4', 'number', 1],
          ['Factor', '30.00'],
        ],
        ['Amount', '120.00'],
        { cents: true },
      ),
    ]);
    expect(text(part.equations[0].tokens)).toBe('(1.5 + 2.5) × $30.00');
  });

  it('writes a long unrounded amount to four decimals and says so', () => {
    const value = { name: 'x', format: 'dollars', value: '134.013387', source: { kind: 'step' } };
    expect(brief(value)).toEqual({ text: '$134.0134', cut: true });
    expect(brief({ ...value, value: '9.99996' })).toEqual({ text: '$10.0000', cut: true });
    expect(brief({ ...value, value: '79.6413' })).toEqual({ text: '$79.6413', cut: false });
    expect(brief({ ...value, format: 'number', value: '0.123456' })).toEqual({
      text: '0.123456',
      cut: false,
    });
  });
});
