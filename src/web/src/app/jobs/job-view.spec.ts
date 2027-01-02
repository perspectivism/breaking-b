import type { Schemas } from '../api/api';
import {
  chargeReviewName,
  choices,
  claimWorksheet,
  countOf,
  mixedProviderTypes,
  restrictedLines,
  resultRow,
  rowKind,
  statusKind,
  rowStatus,
  dollars,
  partial,
  shownEstimate,
  stateKind,
  stateName,
  statusName,
  barsOf,
  reasonChoice,
} from './job-view';

// HCPCS Level II only; the ZIP code and state are made up for the test.
const cane: Schemas['LineFields'] = {
  code: 'E0100',
  modifiers: ['NU'],
  units: '1',
  dateOfService: '2026-03-02',
  zip: null,
  state: 'ZZ',
  charge: '45',
};

describe('job view', () => {
  it('names job states and result statuses in plain words [BULK-01]', () => {
    expect(stateName('review')).toBe('Ready for review');
    expect(stateKind('rejected')).toBe('critical');
    expect(statusName('provisional')).toBe('Priced with earlier rates');
    expect(chargeReviewName('')).toBe('Not compared: estimate unavailable');
    expect(countOf(1, 'lines')).toBe('1 line');
    expect(countOf(3, 'claims')).toBe('3 claims');
  });

  it('shows a flagged line with its flag text and the CSV columns [BULK-11]', () => {
    const line = {
      claim: 3,
      line: 2,
      controlNumber: 'ABC1',
      editedBeforePricing: true,
      flag: { reason: 'needs-input', text: 'Needs the ZIP code.' },
      input: cane,
      status: 'unavailable',
    } satisfies Schemas['JobLineResult'];
    expect(resultRow(line, (rule) => `Rule ${rule}`)).toEqual({
      key: '3.2',
      claim: 3,
      line: 2,
      controlNumber: 'ABC1',
      code: 'E0100',
      description: '',
      modifiers: 'NU',
      units: '1',
      dateOfService: '2026-03-02',
      zip: '',
      state: 'ZZ',
      charge: '45',
      status: 'unavailable',
      reason: 'Needs the ZIP code.',
      flagged: true,
      denied: false,
      atCost: false,
      edited: true,
      paymentSystem: '',
      pricedAsOf: '',
      allowed: '',
      medicareMet: '',
      medicareNotMet: '',
      patientMet: '',
      patientNotMet: '',
      chargeReview: '',
      coverage: '',
      attention: '',
    });
  });

  it('takes each deductible case of the payments as the CSV does [BULK-11]', () => {
    // A synthetic estimate: only its amounts matter here. Medicare's payment depends on the deductible; the patient's
    // amount here does not, so both cases take its single value.
    const estimate = {
      setting: null,
      qpStatus: null,
      paymentSystem: 'dmepos',
      facts: { chargeReview: { status: 'chargeBelowFeeSchedule', reason: { text: '' } } },
      amounts: {
        allowed: { status: 'available', value: '10.00', beforeEdits: [] },
        medicarePayment: {
          status: 'scenarios',
          beforeEdits: [],
          scenarios: [
            { deductible: 'met', value: '8.00' },
            { deductible: 'notMet', value: '0.00' },
          ],
        },
        patientResponsibility: { status: 'available', value: '2.00', beforeEdits: [] },
      },
      attention: [],
    } as unknown as Schemas['EstimateBody'];
    const line = {
      claim: 1,
      line: 1,
      input: { code: 'E0100', modifiers: ['NU'] },
      status: 'priced',
      requested: { estimates: [estimate], dateBasis: { date: '2026-05-01' } },
    } as unknown as Schemas['JobLineResult'];
    const row = resultRow(line, (rule) => `Rule ${rule}`);
    expect([
      row.allowed,
      row.medicareMet,
      row.medicareNotMet,
      row.patientMet,
      row.patientNotMet,
    ]).toEqual(['10.00', '8.00', '0.00', '2.00', '2.00']);
    const said = (r: typeof row): string => Object.values(rowStatus(r)).join('');
    expect(said(row)).toBe('Priced');
    expect(said({ ...row, status: 'provisional', pricedAsOf: '2026-12-31', flagged: true })).toBe(
      'Priced with earlier rates, as of 2026-12-31, flagged',
    );
    expect(said({ ...row, edited: true })).toBe('Priced, edited before pricing');
    // An estimate without an allowed amount is never called priced (ENG-09).
    expect([said({ ...row, allowed: '' }), rowKind({ ...row, allowed: '' })]).toEqual([
      'No allowed amount',
      'caution',
    ]);
    expect(rowKind(row)).toBe('neutral');
    // Medicare's coding edits deny it, as the worksheet says.
    const denied = resultRow(
      { ...line, reason: { reason: 'ptp_denied', text: 'Synthetic denial.' } },
      (rule) => rule,
    );
    expect([said(denied), rowKind(denied), denied.reason]).toEqual([
      'Denied',
      'critical',
      'Synthetic denial.',
    ]);
    // What decided a line comes before what its claim was flagged for, which would not have changed it.
    const flagged = {
      ...line,
      reason: { reason: 'ptp_denied', text: 'Synthetic denial.' },
      flag: { reason: 'needs-input', text: 'Needs the ZIP code.' },
    };
    expect(resultRow(flagged, (rule) => rule).reason).toBe('Synthetic denial. Needs the ZIP code.');
    // The flag asks for the entry the line lacks, so it is said once.
    const lacking = {
      ...flagged,
      reason: { reason: 'missing_input', text: 'Enter the ZIP code.' },
    };
    expect(resultRow(lacking, (rule) => rule).reason).toBe('Needs the ZIP code.');
    expect(resultRow({ ...lacking, flag: null }, (rule) => rule).reason).toBe(
      'Enter the ZIP code.',
    );
    const own = resultRow(
      { ...line, status: 'unavailable', reason: { reason: 'cost_based', text: 'At cost.' } },
      (rule) => rule,
    );
    expect([said(own), rowKind(own), own.reason]).toEqual(['Paid at cost', 'muted', 'At cost.']);
    expect(dollars('8.00')).toBe('$8.00');
    expect(dollars('1035.00')).toBe('$1,035.00');
    expect(dollars('')).toBe('');
    expect([partial(0), partial(1), partial(2)]).toEqual([
      'Partial: some lines have no estimate',
      'Partial: 1 line has no amount',
      'Partial: 2 lines have no amount',
    ]);
  });

  it('counts each line once by what came of it, then the claims [BULK-11, DSN-08]', () => {
    const bars = barsOf({
      linesRead: 4,
      claimsRead: 2,
      outcomes: [
        { outcome: 'priced', lines: 2 },
        { outcome: 'denied', lines: 1 },
        { outcome: 'noAllowedAmount', lines: 1 },
      ],
      counts: [
        { status: 'priced', of: 'lines', count: 4 },
        { status: 'flagged', of: 'claims', count: 1 },
        { status: 'otherInsurer', of: 'claims', count: 1 },
      ],
    } as unknown as Schemas['JobSummary']);
    expect(bars.map((b) => [statusName(b.status), b.count, b.of, b.share])).toEqual([
      ['Priced', 2, 'lines', 50],
      ['Denied', 1, 'lines', 25],
      ['No allowed amount', 1, 'lines', 25],
      ['Flagged', 1, 'claims', 50],
      ['For other insurers', 1, 'claims', 50],
    ]);
    // Nothing is wrong with another insurer's claim, so it has no mark of an error (BULK-02).
    expect(['otherInsurer', 'skipped'].map(statusKind)).toEqual(['muted', 'critical']);
  });

  it('names a reason in a filter in plain words, cut where it is long [BULK-11]', () => {
    const named = (text: string) => reasonChoice({ reason: 'some_code', text });
    expect(named('An input that pricing needs is missing.')).toBe(
      'An input that pricing needs is missing',
    );
    expect(named('Units above a limit: denied. See the edit.')).toBe('Units above a limit: denied');
    expect(named('')).toBe('some_code');
    const long = named(`${'word '.repeat(30)}end`);
    expect(long.length).toBeLessThanOrEqual(101);
    expect(long.endsWith('word…')).toBe(true);
  });

  it("says the code's description, its coverage and what needs attention [DESC-05, CODE-06, RES-04]", () => {
    // Synthetic texts: only where each goes matters here.
    const line = {
      claim: 1,
      line: 1,
      input: { code: 'E0100', modifiers: [] },
      status: 'unavailable',
      description: 'Synthetic cane',
      requested: {
        estimates: [],
        dateBasis: { date: '2026-05-01' },
        coverage: { text: 'Synthetic coverage text', notCovered: true },
        unavailable: { text: 'No rate for this date.' },
        attention: [
          { text: 'No rate for this date.' },
          { text: 'Not checked: units.', checks: ['x.units'] },
          { text: 'Load 2026.' },
        ],
      },
    } as unknown as Schemas['JobLineResult'];
    const row = resultRow(line, (rule) => `Rule ${rule}`);
    // The reason is not said twice, and whole sentences stand after each other.
    expect([row.description, row.coverage, row.reason, row.attention]).toEqual([
      'Synthetic cane',
      'Synthetic coverage text',
      'No rate for this date.',
      'Not covered. Rule x.units: Not checked: units. Load 2026.',
    ]);
  });

  it("says with the line's reason that its state is not its ZIP code's, and not twice [BULK-11]", () => {
    // Synthetic texts: only where each goes matters here.
    const line = {
      claim: 1,
      line: 1,
      input: { code: 'E0100', modifiers: ['NU'] },
      status: 'priced',
      requested: {
        dateBasis: { date: '2026-05-01' },
        estimates: [
          {
            setting: null,
            qpStatus: null,
            paymentSystem: 'dmepos',
            facts: { chargeReview: { status: 'withinRange', reason: { text: '' } } },
            amounts: {},
            attention: [
              { reason: 'zip_state_differs', text: 'The ZIP code is elsewhere.' },
              { reason: 'other', text: 'Something else.' },
            ],
          },
        ],
        attention: [],
      },
    } as unknown as Schemas['JobLineResult'];
    const row = resultRow(line, (rule) => rule);
    expect([row.reason, row.attention]).toEqual(['The ZIP code is elsewhere.', 'Something else.']);
  });

  it('shows the non-facility, not-qualifying estimate of a line that has several [BULK-11]', () => {
    // Only the setting and status matter here; the rest of each estimate is left out.
    const estimate = (setting: string | null, qpStatus: string | null) =>
      ({ setting, qpStatus }) as unknown as Schemas['EstimateBody'];
    const facilityQp = estimate('facility', 'qp');
    const nonFacilityNotQp = estimate('nonFacility', 'notQp');
    expect(shownEstimate([facilityQp, nonFacilityNotQp])).toBe(nonFacilityNotQp);
    const plain = estimate(null, null);
    expect(shownEstimate([plain])).toBe(plain);
    expect(shownEstimate([facilityQp])).toBe(facilityQp);
    expect(shownEstimate([])).toBeUndefined();
  });

  it('opens a claim as a worksheet with every uploaded value marked [BULK-01] [WS-05]', () => {
    const claim = {
      claim: 3,
      controlNumber: null,
      lines: [{ line: 1, fields: cane, flag: null, original: null, restriction: null }],
    } satisfies Schemas['JobClaimBody'];
    const worksheet = claimWorksheet(claim);
    expect(worksheet.uploadMarked).toEqual([]);
    expect(worksheet.lines).toHaveLength(1);
    const first = worksheet.lines[0];
    expect(first.code).toBe('E0100');
    expect(first.modifiers).toEqual(['NU']);
    expect([...first.uploadMarked].sort()).toEqual([
      'charge',
      'code',
      'dateOfService',
      'modifiers',
      'units',
    ]);
  });

  it('takes the provider type from the upload only when every line has the same one [EDI-01]', () => {
    const claim = (...types: (string | null)[]) =>
      claimWorksheet({
        claim: 1,
        controlNumber: null,
        lines: types.map((providerType, i) => ({
          line: i + 1,
          fields: { ...cane, providerType },
          flag: null,
          original: null,
          restriction: null,
        })),
      });
    const agreed = claim('nursePractitioner', 'nursePractitioner');
    expect(agreed.providerType).toBe('nursePractitioner');
    expect(agreed.uploadMarked).toContain('providerType');
    for (const mixed of [
      claim('nursePractitioner', 'physician'),
      claim('nursePractitioner', null),
    ]) {
      expect(mixed.providerType).toBe('');
      expect(mixed.uploadMarked).not.toContain('providerType');
    }
  });

  it('tells before opening a claim whose lines the job priced as different provider types [EDI-01]', () => {
    const claim = (...types: (string | null)[]) => ({
      claim: 4,
      controlNumber: null,
      lines: types.map((providerType, i) => ({
        line: i + 1,
        fields: { ...cane, providerType },
        flag: null,
        original: null,
        restriction: null,
      })),
    });
    expect(mixedProviderTypes(claim('nursePractitioner', 'nursePractitioner'))).toBeNull();
    expect(mixedProviderTypes(claim('nursePractitioner', null))).toBe(
      "The job priced claim 4's lines as different provider types: line 1 as nurse practitioner, line 2 as physician (assumed). The worksheet prices every line as one provider type, physician unless you choose another. So its estimate can differ from the job's.",
    );
    const places = {
      claim: 5,
      controlNumber: null,
      lines: ['facility', null].map((setting, i) => ({
        line: i + 1,
        fields: { ...cane, setting },
        flag: null,
        original: null,
        restriction: null,
      })),
    };
    expect(mixedProviderTypes(places)).toBe(
      "Claim 5's places of service set different rates: line 1 at facility rate, line 2 at both rates. The worksheet prices every line in one setting, and shows both rates until you choose one. So its estimate can differ from the job's.",
    );
    expect(claimWorksheet(places).setting).toBe('');
  });

  it('leaves out of the worksheet a line the job keeps out of pricing [EDI-07, WS-05]', () => {
    const minutes = {
      reason: 'input_invalid',
      text: 'The line counts minutes, and Medicare pays only anesthesia by the minute.',
    };
    const claim = {
      claim: 6,
      controlNumber: null,
      lines: [
        { line: 1, fields: cane, flag: null, original: null, restriction: null },
        // Edited in review to one unit: the restriction stays, so the worksheet must not price it as one.
        {
          line: 2,
          fields: { ...cane, units: '1' },
          flag: minutes,
          original: { ...cane, units: '30' },
          restriction: minutes,
        },
      ],
    } satisfies Schemas['JobClaimBody'];
    expect(claimWorksheet(claim).lines).toHaveLength(1);
    expect(restrictedLines(claim)).toBe(
      'Line 2 of claim 6 stays out of the worksheet: the line counts minutes, and Medicare pays only anesthesia by the minute.',
    );
    expect(restrictedLines({ ...claim, lines: [claim.lines[0]] })).toBeNull();
  });

  it('asks review for a rental month or patients only where a line needs or has one [BULK-01]', () => {
    const bed = { ...cane, code: 'E0260', modifiers: ['RR'] };
    const claim = (lines: Schemas['JobClaimBody']['lines']) =>
      ({ claim: 1, controlNumber: null, lines }) satisfies Schemas['JobClaimBody'];
    const needs = (input: string) => ({ reason: 'missing_input', text: 'Needs it.', input });
    expect(
      choices(claim([{ line: 1, fields: cane, flag: null, original: null, restriction: null }])),
    ).toEqual([]);
    expect(
      choices(
        claim([
          { line: 1, fields: bed, flag: needs('rentalMonth'), original: null, restriction: null },
        ]),
      ),
    ).toEqual(['rentalMonth']);
    expect(
      choices(
        claim([
          {
            line: 1,
            fields: { ...cane, patients: 2 },
            flag: null,
            original: null,
            restriction: null,
          },
          { line: 2, fields: bed, flag: needs('rentalMonth'), original: null, restriction: null },
        ]),
      ),
    ).toEqual(['rentalMonth', 'patients']);
    // A line that is not asked for its month, such as a stimulator's, can still be given one.
    const stimulator = { ...bed, code: 'E0720', rentalRule: 'dmepos.tens-rental' };
    expect(
      choices(
        claim([{ line: 1, fields: stimulator, flag: null, original: null, restriction: null }]),
      ),
    ).toEqual(['rentalMonth']);
  });

  it('carries review choices into the worksheet unmarked [BULK-01] [WS-05]', () => {
    const claim = {
      claim: 1,
      controlNumber: null,
      lines: [
        {
          line: 1,
          fields: { ...cane, rentalMonth: 2 },
          flag: null,
          original: null,
          restriction: null,
        },
      ],
    } satisfies Schemas['JobClaimBody'];
    const first = claimWorksheet(claim).lines[0];
    expect(first.rentalMonth).toBe('2');
    expect(first.uploadMarked).not.toContain('rentalMonth');
  });
});
