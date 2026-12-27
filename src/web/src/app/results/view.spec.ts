import type { Schemas } from '../api/api';
import { newLine, referenceDates, repriced } from '../worksheet/model';
import { emptyWorksheet } from '../worksheet/model';
import {
  affectsText,
  attention,
  bars,
  calculation,
  cents,
  claimLines,
  claims,
  claimsText,
  claimTotal,
  whyNoTotal,
  dollars,
  enteredDeductibles,
  facts,
  groups,
  hospitalPaidText,
  labelsOf,
  lineNames,
  numbers,
  linesOf,
  partial,
  percent,
  pricedOnly,
  rateText,
  reduces,
  referenceLabel,
  referenceNote,
  roundedTo,
  shown,
  shownValue,
  spanText,
  unknownDeductibleYear,
} from './view';

// Amounts are synthetic and arithmetic (labeled synthetic): no CMS value is asserted here.
type Amount = Schemas['AmountBody'];
type Step = Schemas['StepBody'];

const available = (value: string): Amount => ({ status: 'available', value, beforeEdits: [] });
const scenarios = (met: string, notMet: string): Amount => ({
  status: 'scenarios',
  scenarios: [
    { deductible: 'met', value: met },
    { deductible: 'notMet', value: notMet },
  ],
  beforeEdits: [],
});

function total(amount: string, value: Amount, lines = ['1']): Schemas['TotalBody'] {
  return {
    amount,
    value,
    paymentSystem: 'dmepos',
    linesIncluded: lines,
    linesTotal: lines.length,
    excluded: [],
    subtotals: [],
    labels: [],
  };
}

function reduction(value: string, scenario: string | null): Step {
  const v = { name: 'Sequestration', value, format: 'dollars', source: { kind: 'step' } };
  return {
    step: 1,
    rule: 'common.sequestration',
    operation: 'multiply',
    formula: '',
    substituted: '',
    inputs: [],
    facts: [],
    result: v,
    roundedToCents: true,
    case: scenario,
  };
}

function line(
  id: string,
  trace: Step[],
  attention: Schemas['AttentionBody'][] = [],
): Schemas['LineBodyResult'] {
  return {
    id,
    input: { id, code: 'E0100' },
    attention: [],
    availablePricingDates: [],
    dateBasis: { kind: 'requestedDate', date: '2026-05-01', reason: 'requested_date', text: '' },
    estimates: [
      {
        paymentSystem: 'dmepos',
        amounts: {},
        attention,
        checks: [],
        references: [],
        trace,
        facts: {
          dateOfService: '2026-05-01',
          dateBasis: {
            kind: 'requestedDate',
            date: '2026-05-01',
            reason: 'requested_date',
            text: '',
          },
          geographicBasis: 'local',
          defaults: [],
          chargeReview: { status: 'notCompared', reason: { reason: 'r', text: '' } },
        },
      },
    ],
  };
}

describe('Amounts as text', () => {
  it('formats dollars without rounding, with thousands and a minus sign', () => {
    expect(dollars('1234.5')).toBe('$1,234.50');
    expect(dollars('-20.00')).toBe('−$20.00');
  });

  it('shows a rate at its source precision [DSN-09]', () => {
    const source = { kind: 'file' };
    expect(dollars('0.12345')).toBe('$0.12345');
    expect(shown({ name: 'Rate', value: '1.0625', format: 'number', source })).toBe('1.0625');
    expect(shown({ name: 'Rate', value: '12.3456', format: 'dollars', source })).toBe('$12.3456');
  });

  it('counts lines in the singular for one [RES-06]', () => {
    expect(linesOf(1, 1)).toBe('1 of 1 line');
    expect(linesOf(1, 2)).toBe('1 of 2 lines');
  });

  it('reads exact cents, and nothing else', () => {
    expect(cents('62.72')).toBe(6272n);
    expect(cents('-1.5')).toBe(-150n);
    expect(cents('1.234')).toBeNull();
    expect(cents(null)).toBeNull();
  });

  it('says how a step was rounded other than to cents [EXP-01]', () => {
    const step = reduction('0.8667', null);
    expect(roundedTo(step)).toBeNull();
    expect(roundedTo({ ...step, roundedToTenths: true })).toBe('one decimal');
    expect(roundedTo({ ...step, roundedToPlaces: 4 })).toBe('4 decimals');
  });

  it('writes the numbers of a step as the math shows them [EXP-01] [EXP-05]', () => {
    const dollars = (value: string) => ({
      name: 'Amount',
      value,
      format: 'dollars',
      source: { kind: 'step' },
    });
    const step = {
      ...reduction('3472.00', null),
      inputs: [dollars('1736.00'), { ...dollars('2'), format: 'number' }],
    };
    expect(numbers(step)).toBe('$1,736.00 × 2 = $3,472.00, rounded to cents');
    const lesser = {
      ...step,
      operation: 'lesserOf',
      inputs: [dollars('20.00'), dollars('3472.00')],
      result: dollars('20.00'),
      roundedToCents: false,
    };
    expect(numbers(lesser)).toBe('lesser of $20.00 and $3,472.00 = $20.00');
    // An amount only taken over is not said twice.
    expect(numbers({ ...lesser, operation: 'take', inputs: [dollars('60.00')] })).toBe('$60.00');
  });

  it('copies how CMS sets a published amount once per step [EXP-01]', () => {
    const method = 'CMS sets it as a synthetic rate (labeled synthetic).';
    const source = { kind: 'file', file: 'rates.csv', row: 1, method };
    const value = { name: 'Published amount', value: '10.00', format: 'dollars', source };
    const step: Step = {
      ...reduction('20.00', null),
      operation: 'add',
      inputs: [value, value],
    };
    const priced = line('1', [step]);
    const text = calculation(priced, priced.estimates[0], '', (id) => id, new Map());
    expect(text.split('\n').filter((l) => l.trim() === method)).toHaveLength(1);
  });

  it('names lines and the amounts an item affects', () => {
    expect(lineNames(['1'])).toBe('Line 1');
    expect(lineNames(['1', '2', '3'])).toBe('Lines 1, 2 and 3');
    expect(affectsText(['patientResponsibility', 'allowed'])).toBe(
      'Affects the allowed amount and estimated patient responsibility.',
    );
  });
});

describe('The estimated total of a claim (WS-09)', () => {
  const lineOf = (id: string, ...systems: string[]) => {
    const made = line(id, []);
    made.estimates = systems.map((paymentSystem) => ({ ...made.estimates[0], paymentSystem }));
    return made;
  };
  const totalOf = (paymentSystem: string, value: string, lines: string[], setting?: string) => ({
    ...total('allowed', available(value), lines),
    paymentSystem,
    setting,
  });

  it('adds each line once across payment systems', () => {
    const found = claimTotal(
      [lineOf('1', 'dmepos'), lineOf('2', 'clinical-lab')],
      [totalOf('dmepos', '20.10', ['1']), totalOf('clinical-lab', '4.95', ['2'])],
    );
    expect(found?.allowed).toEqual({ low: '25.05', high: '25.05' });
    expect(found?.schedules).toBe(2);
    expect(found?.choice).toBe(false);
    expect(found?.without).toEqual([]);
  });

  it('is a range where an answer decides one of them', () => {
    const found = claimTotal(
      [lineOf('1', 'dmepos'), lineOf('2', 'physician-fee-schedule')],
      [
        totalOf('dmepos', '20.00', ['1']),
        totalOf('physician-fee-schedule', '45.00', ['2'], 'facility'),
        totalOf('physician-fee-schedule', '60.00', ['2'], 'nonFacility'),
      ],
    );
    expect(found && spanText(found.allowed)).toBe('$65.00 to $80.00');
    expect(found?.choice).toBe(true);
  });

  it('splits it between Medicare and the patient, where each part adds up', () => {
    const cane = lineOf('1', 'dmepos');
    cane.estimates[0].trace = [reduction('1.28', 'met'), reduction('0.00', 'notMet')];
    const lab = lineOf('2', 'clinical-lab');
    lab.estimates[0].trace = [reduction('0.10', null)];
    const found = claimTotal(
      [cane, lab],
      [
        total('allowed', available('80.00')),
        total('medicarePayment', scenarios('62.72', '0.00')),
        total('patientResponsibility', scenarios('16.00', '80.00')),
        totalOf('clinical-lab', '5.00', ['2']),
        {
          ...total('medicarePayment', available('4.90'), ['2']),
          paymentSystem: 'clinical-lab',
        },
        {
          ...total('patientResponsibility', available('0.00'), ['2']),
          paymentSystem: 'clinical-lab',
        },
      ],
    );
    expect(found?.allowed.low).toBe('85.00');
    expect(found?.deductible).toBe(true);
    // Where an earlier claim takes all of it, the amounts are the same either way, so nothing is said to depend on it.
    const taken = claimTotal(
      [cane],
      [
        total('allowed', available('80.00')),
        total('medicarePayment', scenarios('62.72', '62.72')),
        total('patientResponsibility', scenarios('16.00', '16.00')),
      ],
    );
    expect(taken?.split.map((p) => spanText(p))).not.toContain('$0.00 to $62.72');
    expect(taken?.deductible).toBe(false);
    expect(found?.split.map((p) => [p.name, spanText(p)])).toEqual([
      ['Medicare pays', '$4.90 to $67.62'],
      ['Federal cut', '$0.10 to $1.38'],
      ['Patient pays', '$16.00 to $80.00'],
    ]);
  });

  it('names the lines it leaves out', () => {
    const none = line('2', []);
    none.estimates = [];
    const found = claimTotal([lineOf('1', 'dmepos'), none], [totalOf('dmepos', '20.00', ['1'])]);
    expect(found?.without).toEqual(['2']);
  });

  it('is none for a line with two payments', () => {
    const both = [
      totalOf('asc', '500.00', ['1']),
      totalOf('physician-fee-schedule', '80.00', ['1']),
    ];
    expect(claimTotal([lineOf('1', 'asc', 'physician-fee-schedule')], both)).toBeNull();
  });

  it('is one for each payee at a facility, with the lines paid to it [PS-04]', () => {
    const [visit, therapy] = [lineOf('1', 'opps', 'physician-fee-schedule'), lineOf('2', 'x')];
    visit.estimates[0].payee = 'facility';
    visit.estimates[1].payee = 'clinician';
    therapy.estimates = [
      { ...therapy.estimates[0], paymentSystem: 'physician-fee-schedule', payee: 'facility' },
    ];
    const found = claims(
      [visit, therapy],
      [
        { ...totalOf('opps', '100.00', ['1']), payee: 'facility' },
        { ...totalOf('physician-fee-schedule', '60.00', ['1']), payee: 'clinician' },
        { ...totalOf('physician-fee-schedule', '30.00', ['2']), payee: 'facility' },
      ],
    );
    expect(claimsText(found)).toBe(
      'The hospital and the clinician each bill Medicare for their own part and are paid separately, so these totals are not added together. A line that is paid to both is on both claims.',
    );
    expect(found.flatMap((c) => c.groups).map((g) => hospitalPaidText(g) !== '')).toEqual([
      false,
      true,
      false,
    ]);
    expect(
      found.map((c) => [c.name, c.total && spanText(c.total.allowed), c.lines, c.groups.length]),
    ).toEqual([
      ['Hospital’s claim', '$130.00', ['1', '2'], 2],
      ['Clinician’s claim', '$60.00', ['1'], 1],
    ]);
  });

  it('says which part of a test each side is paid for [PS-04]', () => {
    const part = (id: string, payee: string, reason?: string) => {
      const own = lineOf(id, 'physician-fee-schedule');
      own.input.setting = 'outpatientHospital';
      own.estimates[0].payee = payee;
      own.estimates[0].facts = {
        ...own.estimates[0].facts,
        defaults: reason ? [{ reason, text: 'The part.' }] : [],
      };
      return own;
    };
    const only = (...lines: Schemas['LineBodyResult'][]) =>
      groups(lines, [
        {
          ...totalOf(
            'physician-fee-schedule',
            '90.00',
            lines.map((l) => l.id),
          ),
          payee: lines[0].estimates[0].payee,
        },
      ])[0];
    const reading = part('1', 'clinician', 'professional_component_only');
    const test = part('1', 'facility', 'technical_component_only');
    const rows = [reading, test, part('1', 'clinician')].map((line) => {
      const [claim] = claims(
        [line],
        [{ ...totalOf('physician-fee-schedule', '90.00', ['1']), payee: line.estimates[0].payee }],
      );
      return claimLines(claim, [line])[0].part;
    });
    expect(rows).toEqual(['Reading the results', 'The test itself', '']);
    expect(facts(only(test)).defaults.map((d) => d.reason)).toEqual(['technical_component_only']);
    // Only a service that is all the hospital's has no part for the clinician.
    expect(hospitalPaidText(only(test))).not.toContain('the clinician is not');
    expect(hospitalPaidText(only(part('1', 'facility')))).toContain('the clinician is not');
  });

  it('lists each claim line by line, and the lines add up to its total [PS-04]', () => {
    const paid = (id: string, ...of: [string, string, string | null][]) => {
      const line = lineOf(id, ...of.map(([system]) => system));
      of.forEach(([, payee, value], i) => {
        line.estimates[i].payee = payee;
        line.estimates[i].amounts = {
          allowed: {
            ...line.estimates[i].amounts['allowed'],
            status: value ? 'available' : 'unavailable',
            value,
          },
        };
      });
      return line;
    };
    const lines = [
      paid('1', ['opps', 'facility', '100.00'], ['physician-fee-schedule', 'clinician', '60.00']),
      paid('2', ['physician-fee-schedule', 'facility', '30.00']),
      paid('3', ['physician-fee-schedule', 'facility', null]),
    ];
    const found = claims(lines, [
      { ...totalOf('opps', '100.00', ['1']), payee: 'facility' },
      { ...totalOf('physician-fee-schedule', '60.00', ['1']), payee: 'clinician' },
      { ...totalOf('physician-fee-schedule', '30.00', ['2']), payee: 'facility' },
    ]);
    const shown = found.map((c) =>
      claimLines(c, lines).map((r) => [r.line, r.system, r.allowed && spanText(r.allowed)]),
    );
    expect(shown).toEqual([
      [
        ['1', 'opps', '$100.00'],
        ['2', 'physician-fee-schedule', '$30.00'],
        ['3', 'physician-fee-schedule', null],
      ],
      [['1', 'physician-fee-schedule', '$60.00']],
    ]);
    expect(found.map((c) => c.total && spanText(c.total.allowed))).toEqual(['$130.00', '$60.00']);
  });

  it('is the only claim where one payee, or none, is named', () => {
    const drug = lineOf('1', 'opps');
    drug.estimates[0].payee = 'facility';
    const [only, ...others] = claims(
      [drug],
      [{ ...totalOf('opps', '50.00', ['1']), payee: 'facility' }],
    );
    expect(others).toEqual([]);
    expect([only.name, only.total && spanText(only.total.allowed)]).toEqual(['', '$50.00']);
  });

  it('is none for national and local amounts together', () => {
    const national = lineOf('1', 'dmepos');
    national.estimates[0].facts = { ...national.estimates[0].facts, geographicBasis: 'national' };
    expect(
      claimTotal(
        [national, lineOf('2', 'clinical-lab')],
        [totalOf('dmepos', '20.00', ['1']), totalOf('clinical-lab', '4.95', ['2'])],
      ),
    ).toBeNull();
  });

  it('leaves out and names a line without an amount, whatever place or fee schedule it is for', () => {
    const [cane, national] = [lineOf('1', 'dmepos'), lineOf('2', 'clinical-lab')];
    national.estimates[0].facts = {
      ...national.estimates[0].facts,
      geographicBasis: 'national',
    };
    const none = {
      ...totalOf('dmepos', '0.00', []),
      value: { status: 'unavailable', value: null, beforeEdits: [] },
    };
    const found = claimTotal([cane, national], [none, totalOf('clinical-lab', '4.95', ['2'])]);
    expect(found?.allowed.low).toBe('4.95');
    expect(found?.without).toEqual(['1']);
    expect(found?.schedules).toBe(1);
  });

  it('says why there is none', () => {
    const both = lineOf('3', 'asc', 'physician-fee-schedule');
    expect(whyNoTotal([both], [])).toBe(
      'Line 3 is priced under more than one fee schedule, so there is no single total.',
    );
    const [cane, lab] = [lineOf('1', 'dmepos'), lineOf('2', 'clinical-lab')];
    const amounts = [totalOf('dmepos', '20.00', ['1']), totalOf('clinical-lab', '4.95', ['2'])];
    expect(whyNoTotal([cane, lab], amounts)).toBe('');
    cane.estimates[0].facts = { ...cane.estimates[0].facts, geographicBasis: 'national' };
    expect(whyNoTotal([cane, lab], amounts)).toContain('Some amounts are national');
    cane.estimates[0].facts = {
      ...lab.estimates[0].facts,
      dateBasis: { ...lab.estimates[0].facts.dateBasis, kind: 'referenceDate', date: '2026-06-30' },
    };
    expect(whyNoTotal([cane, lab], amounts)).toContain('rates from different dates');
  });
});

describe('The deductible choice (ADJ-07)', () => {
  it('is taken out of the facts list, to be explained once above the amounts', () => {
    const priced = line('1', []);
    const unknown = { reason: 'default_deductible', text: 'Both ways.' };
    const unit = { reason: 'default_units', text: 'Assumes 1 unit.' };
    priced.estimates[0].facts.defaults = [unit, unknown];
    const shown = facts(groups([priced], [])[0]);
    expect(shown.deductible).toEqual(unknown);
    expect(shown.defaults).toEqual([unit]);
  });
});

describe('The place an estimate is for (PS-06)', () => {
  it('says in view that an area stands in for a hospital', () => {
    const priced = line('1', []);
    expect(facts(groups([priced], [])[0]).geography).toEqual(['Priced for the location entered']);
    for (const reason of ['area_wage_index', 'hospital_not_known']) {
      priced.estimates[0].facts.defaults = [{ reason, text: '' }];
      expect(facts(groups([priced], [])[0]).geography).toEqual([
        'Estimated for the area, because no hospital was chosen',
      ]);
    }
  });
});

describe('An entered deductible (ADJ-07)', () => {
  const dates = ['2025-12-30', '2026-01-02', '2026-03-01'];

  it('is said for each year it was entered, with what is left', () => {
    expect(
      enteredDeductibles(dates, {
        '2025': { status: 'partlyMet', remaining: '20' },
        '2026': { status: 'unknown', remaining: '' },
      }),
    ).toEqual([
      'Part B deductible for 2025: $20.00 left, as entered. The lines pay it first, in date order.',
    ]);
    expect(
      enteredDeductibles(dates, {
        '2025': { status: 'met', remaining: '' },
        '2026': { status: 'notMet', remaining: '' },
      }),
    ).toEqual([
      'Part B deductible for 2025: met, as entered.',
      'Part B deductible for 2026: none of it paid, as entered. The lines pay it first, in date order.',
    ]);
    expect(enteredDeductibles(dates, {})).toEqual([]);
    expect(
      enteredDeductibles(
        ['2026-01-02'],
        { '2026': { status: 'notMet', remaining: '' } },
        'hospital',
      ),
    ).toEqual([
      'Part B deductible for 2026: none of it paid, as entered. The lines on the hospital’s claim pay it first, then the others, each in date order.',
    ]);
  });

  it('leads Enter the deductible to the first year not entered', () => {
    expect(unknownDeductibleYear(dates, { '2025': { status: 'met', remaining: '' } })).toBe('2026');
    expect(unknownDeductibleYear(dates, {})).toBe('2025');
    expect(
      unknownDeductibleYear(dates, {
        '2025': { status: 'met', remaining: '' },
        '2026': { status: 'partlyMet', remaining: '5' },
      }),
    ).toBeNull();
  });
});

describe('The breakdown bar (DSN-08)', () => {
  const totals = [
    total('allowed', available('80.00')),
    total('medicarePayment', scenarios('62.72', '0.00')),
    total('patientResponsibility', scenarios('16.00', '80.00')),
  ];

  it('draws one bar per scenario when Medicare, its reduction and the patient add up to the allowed amount', () => {
    const [group] = groups(
      [line('1', [reduction('1.28', 'met'), reduction('0.00', 'notMet')])],
      totals,
    );
    const drawn = bars(group);
    expect(drawn.map((b) => b.name)).toEqual([
      'If the deductible is met',
      'If none of the deductible is paid',
    ]);
    expect(drawn[0].segments.map((s) => [s.kind, s.value, s.share])).toEqual([
      ['medicare', '62.72', 78.4],
      ['reduction', '1.28', 1.6],
      ['patient', '16.00', 20],
    ]);
  });

  it('counts a line the deductible does not touch in both cases', () => {
    const [group] = groups(
      [
        line('1', [reduction('1.28', 'met'), reduction('0.00', 'notMet')]),
        line('2', [reduction('2.00', null)]),
      ],
      [
        total('allowed', available('180.00'), ['1', '2']),
        total('medicarePayment', scenarios('160.72', '98.00'), ['1', '2']),
        total('patientResponsibility', scenarios('16.00', '80.00'), ['1', '2']),
      ],
    );
    expect(bars(group).map((b) => b.segments.map((s) => s.value))).toEqual([
      ['160.72', '3.28', '16.00'],
      ['98.00', '2.00', '80.00'],
    ]);
  });

  it('explains the reduction only when a bar has one', () => {
    const [group] = groups(
      [line('1', [reduction('1.28', 'met'), reduction('0.00', 'notMet')])],
      totals,
    );
    expect(reduces(bars(group))).toBe(true);
    const [none] = groups(
      [line('1', [reduction('0.00', 'met'), reduction('0.00', 'notMet')])],
      [
        total('allowed', available('80.00')),
        total('medicarePayment', scenarios('64.00', '0.00')),
        total('patientResponsibility', scenarios('16.00', '80.00')),
      ],
    );
    expect(bars(none)).toHaveLength(2);
    expect(reduces(bars(none))).toBe(false);
  });

  it('draws nothing when the segments do not add up, or without the trace', () => {
    expect(
      bars(groups([line('1', [reduction('1.00', 'met'), reduction('0.00', 'notMet')])], totals)[0]),
    ).toEqual([]);
    const untraced = line('1', []);
    untraced.estimates[0].trace = null;
    expect(bars(groups([untraced], totals)[0])).toEqual([]);
  });

  it('draws the priced lines where another has no amount, and nothing where the amounts are for different lines', () => {
    const some = (amount: string, value: Amount, lines: string[]): Schemas['TotalBody'] => ({
      ...total(amount, { status: 'unavailable', beforeEdits: [] }, lines),
      linesTotal: 2,
      subtotals: [
        {
          value,
          linesIncluded: lines,
          labels: [],
          basisDate: null,
          dateBasis: null,
          geographicBasis: 'local',
        },
      ],
    });
    const priced = line('1', [reduction('1.28', 'met'), reduction('0.00', 'notMet')]);
    const none = line('2', []);
    const [paid, owed] = [scenarios('62.72', '0.00'), scenarios('16.00', '80.00')];
    const same = [
      some('allowed', available('80.00'), ['1']),
      some('medicarePayment', paid, ['1']),
      some('patientResponsibility', owed, ['1']),
    ];
    expect(bars(groups([priced, none], same)[0])).toHaveLength(2);
    expect(claimTotal([priced, none], same)?.split.map((s) => spanText(s))).toEqual([
      '$0.00 to $62.72',
      '$0.00 to $1.28',
      '$16.00 to $80.00',
    ]);
    const differ = [total('allowed', available('80.00'), ['1', '2']), ...same.slice(1)];
    expect(bars(groups([priced, none], differ)[0])).toEqual([]);
  });

  it('splits a claim with a denied line, for which no one pays anything', () => {
    const cane = line('1', [reduction('1.28', null)]);
    const denied = line('2', []);
    denied.estimates[0].paymentSystem = 'clinical-lab';
    const of = (paymentSystem: string, id: string, values: string[]) =>
      ['allowed', 'medicarePayment', 'patientResponsibility'].map((kind, i) => ({
        ...total(kind, available(values[i]), [id]),
        paymentSystem,
      }));
    const lab = of('clinical-lab', '2', ['0.00', '0.00', '0.00']);
    const found = claimTotal(
      [cane, denied],
      [...of('dmepos', '1', ['80.00', '62.72', '16.00']), ...lab],
    );
    expect(found?.split.map((s) => spanText(s))).toEqual(['$62.72', '$1.28', '$16.00']);
    expect(claimTotal([denied], lab)?.split.map((s) => spanText(s))).toEqual([
      '$0.00',
      '$0.00',
      '$0.00',
    ]);
  });
});

describe('The attention list (RES-06)', () => {
  it('groups by qualifying status, with a line in each status it has no estimate for [ADJ-10]', () => {
    const totals = [
      { ...total('allowed', available('1.00')), qpStatus: 'notQp' },
      { ...total('allowed', available('2.00')), qpStatus: 'qp' },
    ];
    const both = line('1', []);
    const qp = line('2', []);
    const shown = groups(
      [both, { ...qp, estimates: [{ ...qp.estimates[0], qpStatus: 'qp' }] }],
      totals,
    );
    expect(shown.map((g) => [g.qpStatus, g.entries.map((e) => e.line.id)])).toEqual([
      ['notQp', ['1', '2']],
      ['qp', ['1', '2']],
    ]);
  });

  it('puts a line whose setting was entered in each setting group [PS-04]', () => {
    const totals = [
      { ...total('allowed', available('1.00')), setting: 'facility' },
      { ...total('allowed', available('2.00')), setting: 'nonFacility' },
    ];
    const entered = line('1', []);
    const both = line('2', []);
    const shown = groups(
      [
        { ...entered, estimates: [{ ...entered.estimates[0], setting: 'facility' }] },
        {
          ...both,
          estimates: [
            { ...both.estimates[0], setting: 'facility' },
            { ...both.estimates[0], setting: 'nonFacility' },
          ],
        },
      ],
      totals,
    );
    expect(shown.map((g) => [g.setting, g.entries.map((e) => e.line.id)])).toEqual([
      ['facility', ['1', '2']],
      ['nonFacility', ['1', '2']],
    ]);
  });

  it('lists an item once with every line it applies to', () => {
    const item = {
      reason: 'not_implemented_in_release',
      text: 'Not yet.',
      affects: ['allowed'],
      nextSteps: [],
    };
    const [group] = groups([line('1', [], [item]), line('2', [], [item])], []);
    expect(attention(group)).toEqual([{ ...item, lines: ['1', '2'], checks: [] }]);
  });

  it('keeps the checks an item is about, once each', () => {
    const item = (checks: string[]) => ({
      reason: 'requires_claim_history',
      text: 'Needs earlier claims.',
      affects: ['allowed'],
      nextSteps: [],
      checks,
    });
    const [group] = groups(
      [line('1', [], [item(['a.one'])]), line('2', [], [item(['a.one', 'a.two'])])],
      [],
    );
    expect(attention(group)[0].checks).toEqual(['a.one', 'a.two']);
  });
});

describe('Repricing (WS-07, ENG-12)', () => {
  const a = newLine({ code: 'E0100', dateOfService: '2026-05-01' });
  const b = newLine({ code: 'E0100', dateOfService: '2026-05-01' });
  const priced = (lines: Schemas['LineBodyResult'][]) => lines;

  it('marks an unedited line whose amounts changed, and not one that is the same', () => {
    const before = {
      worksheet: { ...emptyWorksheet, lines: [a, b] },
      ids: new Map([
        [a.key, '1'],
        [b.key, '2'],
      ]),
      lines: priced([line('1', []), line('2', [])]),
    };
    before.lines[1].estimates[0].amounts = { patientResponsibility: available('20.00') };
    const after = {
      worksheet: { ...emptyWorksheet, lines: [b] },
      ids: new Map([[b.key, '1']]),
      lines: priced([line('1', [])]),
    };
    after.lines[0].estimates[0].amounts = { patientResponsibility: available('100.00') };
    expect([...repriced(before, after)]).toEqual([b.key]);

    after.lines[0].estimates[0].amounts = { patientResponsibility: available('20.00') };
    expect([...repriced(before, after)]).toEqual([]);
  });

  it('sends accepted reference dates for the lines still on the worksheet', () => {
    const ids = new Map([[b.key, '1']]);
    expect(referenceDates([{ date: '2026-09-30', keys: [a.key, b.key] }], ids)).toEqual([
      { date: '2026-09-30', lines: ['1'] },
    ]);
    expect(referenceDates([{ date: '2026-09-30', keys: [a.key] }], ids)).toEqual([]);
  });
});

describe('Rate sources (EXP-09)', () => {
  const release = {
    dataset: 'd',
    release: 'Synthetic release',
    verified: true,
    title: 'Synthetic fees',
  };

  it("names a Medicare contractor's fees apart from CMS's [PS-09]", () => {
    expect(rateText({ kind: 'cmsDataset', ...release })).toBe('Synthetic fees, Synthetic release');
    expect(rateText({ kind: 'contractorDataset', ...release })).toBe(
      "Medicare contractor's fees: Synthetic fees, Synthetic release",
    );
  });
});

describe('Reference labels [PS-10, PS-11]', () => {
  it('shows the note once, apart from the rest of the label', () => {
    expect(
      referenceLabel(
        `CMS reference amount · Medicare does not pay for this service · ${referenceNote}`,
      ),
    ).toEqual({
      text: 'CMS reference amount · Medicare does not pay for this service',
      note: referenceNote,
    });
  });

  it('leaves a label without the note whole', () => {
    expect(referenceLabel('CMS reference amount unavailable')).toEqual({
      text: 'CMS reference amount unavailable',
      note: null,
    });
  });
});

describe('percent [EXP-01]', () => {
  it('moves the decimal point of the fraction the trace sends, without rounding', () => {
    expect(percent('0.2')).toBe('20');
    expect(percent('0.02')).toBe('2');
    expect(percent('0.0125')).toBe('1.25');
    expect(percent('1')).toBe('100');
    expect(percent('0.15')).toBe('15');
    expect(percent('0.000001')).toBe('0.0001');
    expect(percent('-0.05')).toBe('-5');
  });
});

describe('A total that leaves out a line with no estimate (ENG-09)', () => {
  const supplied = { reason: 'supplied_rate_total', text: 'Includes supplied rates.' };
  const left: Schemas['TotalBody'] = {
    ...total('allowed', { status: 'unavailable', beforeEdits: [] }, ['1']),
    linesTotal: 2,
    excluded: [{ line: '2', reason: 'setting_needed', text: 'Synthetic reason.' }],
    subtotals: [
      {
        value: available('125.00'),
        basisDate: null,
        dateBasis: null,
        geographicBasis: 'local',
        linesIncluded: ['1'],
        labels: [supplied],
      },
    ],
  };

  it('shows its one subtotal in its place, with the labels of that subtotal', () => {
    expect(partial(left)).toBe(true);
    expect(shownValue(left)).toEqual(available('125.00'));
    expect(labelsOf(left)).toEqual([supplied]);
  });

  it('says the engine note once, and nothing when every line has an estimate', () => {
    const label = {
      reason: 'priced_lines_only',
      text: 'For priced lines only. Not included: lines 2 and 4.',
    };
    const unpriced = (id: string) => ({ ...line(id, []), estimates: [] });
    const lines = [line('1', []), unpriced('2'), unpriced('4')];
    expect(pricedOnly({ lines, labels: [label, label, supplied] })).toEqual([label.text]);
    expect(pricedOnly({ lines, labels: [supplied] })).toEqual([]);
    expect(pricedOnly({ lines: [line('1', [])], labels: [label] })).toEqual([]);
  });

  it('keeps its own amount when several subtotals cannot be added', () => {
    const several = { ...left, subtotals: [left.subtotals[0], left.subtotals[0]] };
    expect(partial(several)).toBe(false);
    expect(shownValue(several).status).toBe('unavailable');
  });
});
