import type { Schemas } from '../api/api';
import {
  adjustmentText,
  allowedText,
  codesToCheck,
  comparisonName,
  filesText,
  moneyText,
  reconciliationStatusKind,
  reconciliationStatusName,
  rowCode,
  rowPlace,
  notCompared,
  outcomes,
  paymentCells,
  percentText,
  positionText,
  shares,
} from './reconciliation-view';

// A synthetic report row: HCPCS Level II only, made-up amounts and a made-up control number.
const row: Schemas['ReconciliationResult'] = {
  kind: 'matched',
  status: { reason: 'needs_review', text: 'Needs review.' },
  controlNumber: 'TESTCLAIM1',
  priced: {
    claim: 1,
    line: 2,
    code: 'J0739',
    modifiers: ['JW'],
    dateOfService: '2026-08-01',
    charge: '45',
    units: '3',
    file: null,
    fileClaim: null,
  },
  remittance: {
    file: 1,
    claim: 4,
    line: 1,
    claimStatus: '1',
    code: 'J0739',
    modifiers: ['JW'],
    adjustments: [
      { group: 'CO', reason: '45', amount: '15.00', quantity: null, meaning: null },
      { group: 'PR', reason: '2', amount: '6.00', quantity: null, meaning: 'Coinsurance' },
    ],
  },
};

describe('reconciliation view', () => {
  it('names statuses in plain words and never as a finding [RCN-02]', () => {
    expect(reconciliationStatusName('potential_underpayment')).toBe('Potential underpayment');
    expect(reconciliationStatusKind('potential_overpayment')).toBe('caution');
    expect(reconciliationStatusKind('potential_underpayment')).toBe('critical');
    expect(reconciliationStatusKind('matches_estimate')).toBe('good');
    expect(reconciliationStatusKind('no_comparable_estimate')).toBe('muted');
  });

  // Synthetic: one code paid less on 3 lines, 2 of them with a payment, and denied on 2; another denied on 1.
  const none = { lines: 0, payment: null, paymentLines: 0, allowed: null, allowedLines: 0 };
  const codes: Schemas['ReconciliationCode'][] = [
    {
      code: 'J0739',
      description: 'Synthetic drug, 1 mg',
      descriptionSource: 'cms',
      lines: 7,
      underpaid: {
        lines: 3,
        payment: '-9.80',
        paymentLines: 2,
        allowed: '-15.00',
        allowedLines: 3,
      },
      overpaid: { lines: 1, payment: null, paymentLines: 0, allowed: '5.00', allowedLines: 1 },
      denied: { lines: 2, charge: '90.00', estimatedAllowed: '30.00', estimatedLines: 1 },
    },
    {
      code: 'E0100',
      description: null,
      descriptionSource: null,
      lines: 1,
      underpaid: none,
      overpaid: none,
      denied: { lines: 1, charge: '80.00', estimatedAllowed: null, estimatedLines: 0 },
    },
  ];
  const count = (kind: string, lines: number) => ({
    kind,
    status: 'denied',
    text: 'Denied.',
    lines,
  });

  it('says what each code to check comes to, each way apart, and how many lines it is [RCN-05]', () => {
    expect(codesToCheck(codes, [count('matched', 8)])).toEqual([
      {
        code: 'J0739',
        description: 'Synthetic drug, 1 mg',
        lines: 7,
        underpaid: { amount: '$9.80', of: 'on 3 lines, 2 with a payment' },
        overpaid: { amount: '$5.00', of: 'on 1 line, by the allowed amount' },
        denied: { amount: '$90.00', of: 'billed on 2 lines' },
      },
      {
        code: 'E0100',
        description: null,
        lines: 1,
        underpaid: null,
        overpaid: null,
        denied: { amount: '$80.00', of: 'billed on 1 line' },
      },
    ]);
  });

  it('lists no code when the boxes already say all of it [RCN-05]', () => {
    expect(codesToCheck([], [count('matched', 8)])).toEqual([]);
    expect(codesToCheck(codes.slice(0, 1), [count('matched', 7), count('skipped', 2)])).toEqual([]);
    expect(codesToCheck(codes.slice(0, 1), [count('matched', 8)])).toHaveLength(1);
  });

  // Synthetic: 184 of 200 lines match, 9 are paid less, 2 more, 5 are denied; 14 more are not compared.
  const totals: Schemas['ReconciliationTotals'] = {
    compared: 200,
    matches: 184,
    underpaid: {
      lines: 9,
      payment: '-1240.18',
      paymentLines: 7,
      allowed: '-1500.10',
      allowedLines: 9,
    },
    overpaid: { lines: 2, payment: '88.00', paymentLines: 2, allowed: '110.00', allowedLines: 2 },
    denied: { lines: 5, charge: '2000.00', estimatedAllowed: '610.40', estimatedLines: 4 },
    notCompared: 14,
    claimsNotRead: 1,
  };

  it('says what a report comes to, never setting what is paid less against what is paid more [RCN-05]', () => {
    expect(outcomes(totals)).toEqual([
      {
        status: 'matches_estimate',
        lines: 184,
        figure: '92%',
        details: ['184 of the 200 lines compared match.'],
      },
      {
        status: 'potential_underpayment',
        lines: 9,
        figure: '$1,240.18',
        details: [
          'Less than Medicare was estimated to pay, on 9 lines.',
          'The total is for the 7 with a payment to compare.',
        ],
      },
      {
        status: 'potential_overpayment',
        lines: 2,
        figure: '$88.00',
        details: ['More than Medicare was estimated to pay, on 2 lines.'],
      },
      {
        status: 'denied',
        lines: 5,
        figure: '5 lines',
        details: ['$2,000.00 billed.', 'Medicare was estimated to allow $610.40 for 4 of them.'],
      },
    ]);
    const parts = shares(totals);
    expect(parts.map((p) => p.status)).toEqual([
      'matches_estimate',
      'potential_underpayment',
      'potential_overpayment',
      'denied',
      'not_compared',
    ]);
    expect(parts.reduce((sum, p) => sum + p.percent, 0)).toBeCloseTo(100);
  });

  it('says none in words, and no percentage of nothing [RCN-05]', () => {
    const none = { lines: 0, payment: null, paymentLines: 0, allowed: null, allowedLines: 0 };
    const empty = outcomes({
      compared: 0,
      matches: 0,
      underpaid: none,
      overpaid: none,
      denied: { lines: 0, charge: '0.00', estimatedAllowed: null, estimatedLines: 0 },
      notCompared: 3,
      claimsNotRead: 0,
    });
    expect(empty.map((o) => o.figure)).toEqual(['—', 'None', 'None', 'None']);
    // A packaged line that matches at $0.00 is no denial, so nothing is said about what was allowed.
    expect(empty[3]?.details).toEqual(['No line was denied.']);
    expect(empty[0]?.details).toEqual(['No line could be compared.']);
  });

  it('says where a page is in the list, and what the folded files hold [RCN-05]', () => {
    expect(positionText(1, 25, 1214)).toBe('1 to 25 of 1,214');
    expect(positionText(26, 1, 26)).toBe('26 of 26');
    expect(filesText(1, 0)).toBe('1 835 file, no provider-level adjustments');
    expect(filesText(2, 1)).toBe('2 835 files, 1 provider-level adjustment');
  });

  it('rounds a share down, so 100% means every line [RCN-05]', () => {
    expect(percentText(999, 1000)).toBe('99%');
    expect(percentText(1000, 1000)).toBe('100%');
    expect(percentText(1, 1000)).toBe('Under 1%');
    expect(percentText(0, 1000)).toBe('0%');
  });

  it('counts why lines were not compared, and claims not read apart [DSN-08]', () => {
    expect(
      notCompared([
        { kind: 'remittance', status: 'unmatched', text: '', lines: 1 },
        { kind: 'matched', status: 'matches_estimate', text: '', lines: 2 },
        { kind: 'priced', status: 'unmatched', text: '', lines: 1 },
        { kind: 'skipped', status: 'unmatched', text: '', lines: 1 },
        { kind: 'matched', status: 'needs_review', text: '', lines: 1 },
      ]),
    ).toEqual([
      { status: 'needs_review', text: '1 line' },
      { status: 'unmatched', text: '2 lines, 1 claim not read' },
    ]);
  });

  it('says where a line is, and adjustments with a meaning only where CMS gives one [RCN-03]', () => {
    expect(rowPlace(row)).toEqual(['2026-08-01, line 2']);
    expect(rowPlace({ ...row, remittance: null })).toEqual([
      '2026-08-01',
      'Claim 1 of the job, line 2',
    ]);
    // A job of several claim files says which one, so a claim sent twice is found in both.
    const priced = row.priced && { ...row.priced, claim: 4, file: 2, fileClaim: 1 };
    expect(rowPlace({ ...row, remittance: null, priced })).toEqual([
      '2026-08-01',
      'Claim file 2, claim 1, line 2',
    ]);
    expect(rowPlace({ ...row, priced: null })).toEqual(['835 file 1, claim 4, line 1']);
    expect(rowCode(row)).toBe('J0739 JW');
    expect(row.remittance?.adjustments?.map(adjustmentText)).toEqual([
      'CO-45 $15.00',
      'PR-2 $6.00 Coinsurance',
    ]);
    expect(moneyText(null)).toBe('—');
    expect(moneyText('-1.96')).toBe('−$1.96');
  });

  it('sets the payment against its estimate, and says in words what Medicare allowed [RCN-02]', () => {
    const comparison: Schemas['Comparison'] = {
      paymentSystem: 'opps',
      setting: null,
      qpStatus: null,
      estimatedAllowed: '30.00',
      reportedAllowed: '25.00',
      allowedDifference: '-5.00',
      estimatedPayment: '24.50',
      reportedPayment: '19.60',
      paymentDifference: '-4.90',
    };
    const as = (reason: string, c: Partial<Schemas['Comparison']> = {}): string | null =>
      allowedText({ ...row, status: { reason, text: '' } }, { ...comparison, ...c });
    expect(paymentCells(row, comparison)).toEqual({
      estimated: '$24.50',
      paid: '$19.60',
      difference: '−$4.90',
    });
    expect(paymentCells(row, { ...comparison, paymentDifference: '4.90' }).difference).toBe(
      '+$4.90',
    );
    expect(paymentCells(row, null)).toEqual({ estimated: '—', paid: '—', difference: '—' });
    expect(as('potential_underpayment')).toBe(
      'Medicare allowed $25.00 for this service, $5.00 less than the estimated $30.00.',
    );
    expect(
      as('potential_underpayment', { reportedAllowed: '30.00', allowedDifference: '0.00' }),
    ).toBe(
      'Medicare allowed $30.00 for this service, as estimated; the difference is in the adjustments after that.',
    );
    expect(as('needs_review', { reportedAllowed: '30.01', allowedDifference: '0.01' })).toBe(
      'Medicare allowed $30.01 for this service, as estimated.',
    );
    expect(as('needs_review', { allowedDifference: null })).toBe(
      'Medicare allowed $25.00 for this service; the estimate is $30.00.',
    );
    expect(as('denied', { reportedAllowed: null })).toBe(
      'Medicare allowed nothing for this service; the estimate is $30.00.',
    );
    expect(as('matches_estimate')).toBeNull();
    expect(as('needs_review', { reportedAllowed: null })).toBe(
      'The estimated allowed amount is $30.00.',
    );
    expect(
      allowedText({ ...row, remittance: { ...row.remittance, allowed: '25.00' } as never }, null),
    ).toBe('Medicare allowed $25.00 for this service.');
    expect(
      allowedText({ ...row, remittance: { ...row.remittance, allowed: '-25.00' } as never }, null),
    ).toBeNull();
  });

  it('names the estimate a comparison is with [ADJ-10]', () => {
    expect(comparisonName({ paymentSystem: 'opps', setting: null, qpStatus: null })).not.toContain(
      '·',
    );
    expect(
      comparisonName({ paymentSystem: 'physician', setting: 'facility', qpStatus: 'qp' }),
    ).toMatch(/· Facility rate · Qualifying Alternative Payment Model participant$/);
  });
});
