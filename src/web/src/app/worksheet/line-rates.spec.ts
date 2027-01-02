import type { Line } from '../results/view';
import { denialsOf, ratesOf, type Rates, waitText } from './line-rates';

/** A synthetic line result: only what a rate reads of it. */
function line(
  estimates: readonly {
    readonly value: string | null;
    readonly setting?: string;
    readonly system?: string;
    readonly basis?: string;
    readonly why?: string;
    readonly payee?: string;
  }[],
  unavailable?: string,
): Line {
  return {
    estimates: estimates.map((e) => ({
      paymentSystem: e.system ?? 'physician-fee-schedule',
      setting: e.setting ?? null,
      payee: e.payee ?? null,
      facts: { geographicBasis: e.basis ?? 'local' },
      attention: [],
      amounts: {
        feeSchedule: { value: e.value, reason: e.why ? { reason: 'x', text: e.why } : null },
      },
    })),
    attention: [],
    unavailable: unavailable ? { reason: 'x', text: unavailable } : null,
  } as unknown as Line;
}

describe('waitText [ENG-14]', () => {
  const loading = (text: string) => ({ reason: 'still_loading', text });
  const answer = (lines: object[], notes: object[]) =>
    waitText({ lines, notes } as unknown as Parameters<typeof waitText>[0]);

  it('names what the first waiting line waits for, not every file', () => {
    const all = loading('Every file.');
    expect(answer([{ estimates: [], unavailable: loading('The codes.') }], [all])).toBe(
      'The codes.',
    );
    const withheld = { estimates: [{ amounts: { allowed: { reason: loading('The edits.') } } }] };
    expect(answer([{ estimates: [] }, withheld], [all])).toBe('The edits.');
    expect(answer([{ estimates: [] }], [all])).toBe('Every file.');
    expect(answer([withheld], [])).toBe('');
  });
});

describe('ratesOf [WS-08]', () => {
  it('shows one rate with no label when every estimate has the same', () => {
    expect(
      ratesOf(
        line([
          { value: '10.00', setting: 'facility' },
          { value: '10.00', setting: 'nonFacility' },
        ]),
      ),
    ).toEqual({
      kind: 'rates',
      national: false,
      rates: [{ label: '', value: '10.00' }],
      lacks: [],
    });
  });

  it('names what each rate applies to when they differ', () => {
    const rate = ratesOf(
      line([
        { value: '8.00', setting: 'facility' },
        { value: '10.00', setting: 'nonFacility' },
      ]),
    );
    expect(rate.kind === 'rates' && rate.rates.map((r) => r.value)).toEqual(['8.00', '10.00']);
    expect(rate.kind === 'rates' && rate.rates.every((r) => r.label !== '')).toBe(true);
  });

  it('shows the range of more than two, and never one across payment systems', () => {
    const many = line([
      { value: '8.00', setting: 'facility' },
      { value: '100.00', setting: 'nonFacility' },
      { value: '9.00', setting: 'facility' },
    ]);
    expect(ratesOf(many)).toMatchObject({ rates: [{ label: '', value: '8.00', to: '100.00' }] });
    const mixed = line([
      { value: '8.00', setting: 'facility' },
      { value: '10.00', setting: 'nonFacility' },
      { value: '500.00', system: 'asc' },
    ]);
    const rate = ratesOf(mixed);
    expect(rate.kind === 'rates' && rate.rates.map((r) => [r.value, r.to])).toEqual([
      ['8.00', '10.00'],
      ['500.00', undefined],
    ]);
    expect(rate.kind === 'rates' && rate.rates.every((r) => r.label !== '')).toBe(true);
  });

  it('says who is paid each rate where one fee schedule pays a hospital and the clinician [PS-04]', () => {
    const rate = ratesOf(
      line([
        { value: '90.00', payee: 'facility' },
        { value: '60.00', payee: 'clinician', setting: 'facility' },
      ]),
    );
    expect(rate.kind === 'rates' && rate.rates.map((r) => [r.label, r.value])).toEqual([
      ['Physician fee schedule, paid to the hospital', '90.00'],
      ['Physician fee schedule, paid to the clinician', '60.00'],
    ]);
  });

  it('names the part of another payment that still lacks an answer [PS-04, RES-04]', () => {
    const both = line([{ value: '60.00' }, { value: null, why: 'Enter a CBSA.', system: 'asc' }]);
    const [, center] = both.estimates;
    center.amounts['feeSchedule'].reason = { reason: 'missing_input', text: 'Enter a CBSA.' };
    center.attention = [
      {
        reason: 'missing_input',
        text: 'Enter a CBSA.',
        affects: [],
        nextSteps: [{ action: 'enterInput', fills: [], parameter: 'cbsa' }],
        checks: [],
      },
    ];
    expect(ratesOf(both)).toMatchObject({ lacks: [expect.stringMatching(/: needs a location$/)] });
    // What no answer changes is left to the estimate.
    center.amounts['feeSchedule'].reason = { reason: 'contractor_priced', text: 'Synthetic' };
    expect(ratesOf(both)).toMatchObject({ lacks: [] });
  });

  it('says a national rate is national, never as if it were local [WS-01]', () => {
    expect(ratesOf(line([{ value: '10.00', basis: 'national' }]))).toMatchObject({
      national: true,
    });
  });

  it('says that Medicare denies a line, never its rate, where every estimate is denied [WS-08]', () => {
    const over = line([
      { value: '1000.00', setting: 'facility' },
      { value: '1200.00', setting: 'nonFacility' },
    ]);
    const deny = (e: Line['estimates'][number]) => {
      e.facts.defaults = [{ reason: 'mue_line_denied', text: 'Too many units.' }];
      e.amounts['allowed'] = { status: 'available', value: '0.00', beforeEdits: [] };
    };
    deny(over.estimates[0]);
    expect(ratesOf(over)).toMatchObject({ kind: 'rates' });
    deny(over.estimates[1]);
    expect(ratesOf(over)).toEqual({ kind: 'none', text: 'Too many units.', denied: true });
  });

  it('says which part of a line is denied, and keeps the rate of the part that is paid [WS-08, PS-04]', () => {
    const visit = line([{ value: '100.00' }, { value: '200.00' }]);
    const [hospital, clinician] = visit.estimates;
    hospital.payee = 'facility';
    clinician.payee = 'clinician';
    const deny = (e: Line['estimates'][number], text: string) => {
      e.facts.defaults = [{ reason: 'mue_line_denied', text }];
      e.amounts['allowed'] = { status: 'available', value: '0.00', beforeEdits: [] };
    };
    deny(clinician, 'Over 1 unit.');
    const part = ratesOf(visit);
    expect(part).toMatchObject({
      kind: 'rates',
      rates: [{ label: 'paid to the hospital', value: '100.00' }],
      denials: ['Medicare pays the clinician nothing for this line. Over 1 unit.'],
    });
    expect(denialsOf({ kind: 'loading', before: part as Rates, asking: true })).toEqual(
      denialsOf(part),
    );
    deny(hospital, 'Over 2 units.');
    expect(denialsOf(ratesOf(visit))).toEqual([
      'Medicare pays the hospital nothing for this line. Over 2 units. Medicare pays the clinician nothing for this line. Over 1 unit.',
    ]);
  });

  it('says that a surgery center, not a hospital, is paid nothing [WS-08, PS-04]', () => {
    const visit = line([{ value: '100.00' }, { value: '200.00' }]);
    const [center, clinician] = visit.estimates;
    Object.assign(center, { paymentSystem: 'asc', payee: 'facility' });
    clinician.payee = 'clinician';
    center.facts.defaults = [{ reason: 'mue_day_denied', text: 'Over 2 units.' }];
    center.amounts['allowed'] = { status: 'available', value: '0.00', beforeEdits: [] };
    expect(ratesOf(visit)).toMatchObject({
      denials: ['Medicare pays the surgery center nothing for this line. Over 2 units.'],
    });
  });

  it('says beside the rate what a claim needs for Medicare to pay it [WS-08]', () => {
    const kits = line([{ value: '209.40' }]);
    kits.estimates[0].attention = [
      { reason: 'mue_days_needed', text: '', affects: [], nextSteps: [], checks: [] },
    ];
    expect(ratesOf(kits)).toMatchObject({
      kind: 'rates',
      lacks: ['Paid only with a first and last date'],
    });
  });

  it('shows no rate for a part that is packaged into another line [WS-08, PS-04]', () => {
    const packaged = (l: Line) => {
      Object.assign(l.estimates[0], { paymentSystem: 'opps', payee: 'facility' });
      const reason = { reason: 'no_separate_payment', text: 'Packaged into line 1.' };
      l.estimates[0].amounts['allowed'] = {
        status: 'unavailable',
        reason,
      } as unknown as Line['estimates'][number]['amounts'][string];
      l.estimates[0].amounts['medicarePayment'] = {
        status: 'available',
        value: '0.00',
      } as unknown as Line['estimates'][number]['amounts'][string];
      return l;
    };
    // The clinician is still paid for the visit.
    const visit = packaged(line([{ value: '600.00' }, { value: '190.00' }]));
    visit.estimates[1].payee = 'clinician';
    expect(ratesOf(visit)).toMatchObject({
      kind: 'rates',
      rates: [{ label: 'Physician fee schedule', value: '190.00' }],
      unpaid: ['Hospital outpatient department: not paid separately'],
    });
    // Nobody is paid for an injection its nurse gives: the clinician's part is the hospital's, which is packaged.
    const given = packaged(line([{ value: '220.00' }, { value: null, why: 'Paid to it.' }]));
    expect(ratesOf(given)).toEqual({
      kind: 'none',
      text: 'Packaged into line 1.',
      why: { text: 'Not paid separately', mark: null },
    });
  });

  it('says why there is no rate, never zero', () => {
    expect(ratesOf(line([], 'Not in the code set.'))).toEqual({
      kind: 'none',
      text: 'Not in the code set.',
      why: { text: 'No amount', mark: null },
    });
    expect(ratesOf(line([{ value: null, why: 'Needs a ZIP code.' }]))).toEqual({
      kind: 'none',
      text: 'Needs a ZIP code.',
      why: { text: 'No amount', mark: null },
    });
    // What the person can correct is marked so, in the words the estimate uses (RES-04).
    const both = line([], 'NU and RR cannot be used together.');
    both.attention = [
      {
        reason: 'modifiers_conflict',
        text: '',
        affects: [],
        nextSteps: [{ action: 'enterInput', fills: [], parameter: 'modifiers' }],
        checks: [],
      },
    ];
    both.unavailable = { reason: 'modifiers_conflict', text: 'NU and RR cannot be used together.' };
    expect(ratesOf(both)).toMatchObject({ why: { text: 'Check the modifiers', mark: 'caution' } });
  });
});
