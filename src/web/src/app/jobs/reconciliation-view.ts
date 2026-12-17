import type { Schemas } from '../api/api';
import { dollars, qpStatusName, settingName, systemName } from '../results/view';
import type { StatusKind } from '../shared/status';

/** The reconciliation statuses in the order the chart shows them (RCN-02, DSN-08). */
export const reconciliationStatuses = [
  'matches_estimate',
  'potential_underpayment',
  'potential_overpayment',
  'needs_review',
  'no_comparable_estimate',
  'unmatched',
] as const;

const statusNames: Readonly<Record<string, string>> = {
  matches_estimate: 'Matches estimate',
  needs_review: 'Needs review',
  no_comparable_estimate: 'No comparable estimate',
  potential_overpayment: 'Potential overpayment',
  potential_underpayment: 'Potential underpayment',
  unmatched: 'Unmatched',
};

/** A reconciliation status in plain words; the reason-code catalog's text says what it means (RES-04). */
export function reconciliationStatusName(status: string): string {
  return statusNames[status] ?? status;
}

/** Each status's kind (DSN-06): a possible discrepancy or an uncertain comparison asks for attention. */
export function reconciliationStatusKind(status: string): StatusKind {
  switch (status) {
    case 'matches_estimate':
      return 'neutral';
    case 'potential_underpayment':
    case 'potential_overpayment':
    case 'needs_review':
      return 'caution';
    case 'unmatched':
      return 'info';
    default:
      return 'muted';
  }
}

const stateNames: Readonly<Record<string, string>> = {
  complete: 'Complete',
  failed: 'Failed',
  queued: 'Waiting to compare',
  running: 'Comparing',
};

export function reconciliationStateName(state: string): string {
  return stateNames[state] ?? state;
}

/**
 * One bar of the status chart (DSN-08): its lines, priced or remittance, and its remittance claims that could not be
 * read, counted apart and labeled; its share is of every row of the report.
 */
export interface StatusBar {
  readonly status: string;
  readonly lines: number;
  readonly claims: number;
  readonly share: number;
  readonly text: string;
}

/** The status chart: each status with rows, in order. */
export function statusBars(counts: readonly Schemas['ReconciliationStatusCount'][]): StatusBar[] {
  const total = Math.max(
    counts.reduce((sum, c) => sum + Number(c.lines), 0),
    1,
  );
  const sum = (rows: readonly Schemas['ReconciliationStatusCount'][]): number =>
    rows.reduce((all, c) => all + Number(c.lines), 0);
  return reconciliationStatuses
    .map((status) => {
      const rows = counts.filter((c) => c.status === status);
      const claims = sum(rows.filter((c) => c.kind === 'skipped'));
      const lines = sum(rows.filter((c) => c.kind !== 'skipped'));
      const text = [
        lines > 0 ? `${String(lines)} ${lines === 1 ? 'line' : 'lines'}` : '',
        claims > 0 ? `${String(claims)} ${claims === 1 ? 'claim' : 'claims'} not read` : '',
      ]
        .filter((t) => t !== '')
        .join(', ');
      return { status, lines, claims, share: (100 * (lines + claims)) / total, text };
    })
    .filter((b) => b.lines + b.claims > 0);
}

/** Where the row's line is in the job, or a dash when no priced line matched. */
export function jobPlace(row: Schemas['ReconciliationResult']): string {
  return row.priced ? `Claim ${String(row.priced.claim)}, line ${String(row.priced.line)}` : '—';
}

/** Where the row's line is in the attached 835 files, or a dash when no remittance line matched. */
export function remittancePlace(row: Schemas['ReconciliationResult']): string {
  const r = row.remittance;
  if (!r) {
    return '—';
  }
  return (
    `File ${String(r.file)}, claim ${String(r.claim)}` +
    (r.line === null || r.line === undefined ? '' : `, line ${String(r.line)}`)
  );
}

/** The code with its modifiers, as priced, else as paid. */
export function rowCode(row: Schemas['ReconciliationResult']): string {
  const code = row.priced?.code ?? row.remittance?.code ?? '';
  const modifiers = row.priced?.modifiers ?? row.remittance?.modifiers ?? [];
  return [code, ...modifiers].join(' ').trim();
}

/** The estimate a comparison is with: its payment system, and its setting or QP status where it has several. */
export function comparisonName(comparison: Schemas['Comparison']): string {
  return [
    systemName(comparison.paymentSystem),
    comparison.setting ? settingName(comparison.setting) : null,
    comparison.qpStatus ? qpStatusName(comparison.qpStatus) : null,
  ]
    .filter((p) => p !== null)
    .join(' · ');
}

/** An amount, or a dash when there is none. */
export function moneyText(value: string | number | null | undefined): string {
  return value === null || value === undefined ? '—' : dollars(String(value));
}

/** Adjustments as reported: group and reason code, amount, and a meaning only where CMS documents one (RCN-03). */
export function adjustmentsText(
  adjustments: readonly Schemas['ReportedAdjustment'][] | null | undefined,
): string {
  return (adjustments ?? [])
    .map(
      (a) => `${a.group}-${a.reason} ${dollars(a.amount)}` + (a.meaning ? ` (${a.meaning})` : ''),
    )
    .join('; ');
}
