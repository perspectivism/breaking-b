import type { Schemas } from '../api/api';
import {
  adjustmentsText,
  comparisonName,
  moneyText,
  reconciliationStatusKind,
  reconciliationStatusName,
  rowCode,
  jobPlace,
  remittancePlace,
  statusBars,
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
    expect(reconciliationStatusKind('matches_estimate')).toBe('neutral');
    expect(reconciliationStatusKind('no_comparable_estimate')).toBe('muted');
  });

  it('charts each status once, in order, counting lines and claims not read apart [DSN-08]', () => {
    const bars = statusBars([
      { kind: 'remittance', status: 'unmatched', text: '', lines: 1 },
      { kind: 'matched', status: 'matches_estimate', text: '', lines: 2 },
      { kind: 'priced', status: 'unmatched', text: '', lines: 1 },
      { kind: 'skipped', status: 'unmatched', text: '', lines: 1 },
    ]);
    expect(bars.map((b) => [b.status, b.text, b.share])).toEqual([
      ['matches_estimate', '2 lines', 40],
      ['unmatched', '2 lines, 1 claim not read', 60],
    ]);
  });

  it('shows both lines of a row, and adjustments with a meaning only where CMS gives one [RCN-03]', () => {
    expect(jobPlace(row)).toBe('Claim 1, line 2');
    expect(remittancePlace(row)).toBe('File 1, claim 4, line 1');
    expect(jobPlace({ ...row, priced: null })).toBe('—');
    expect(remittancePlace({ ...row, remittance: null })).toBe('—');
    expect(rowCode(row)).toBe('J0739 JW');
    expect(adjustmentsText(row.remittance?.adjustments)).toBe(
      'CO-45 $15.00; PR-2 $6.00 (Coinsurance)',
    );
    expect(moneyText(null)).toBe('—');
    expect(moneyText('-1.96')).toBe('−$1.96');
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
