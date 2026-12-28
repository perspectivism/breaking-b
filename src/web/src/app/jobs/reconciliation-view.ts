import type { Schemas } from '../api/api';
import { dollars, qpStatusName, settingName, systemName } from '../results/view';
import type { StatusKind } from '../shared/status';

/** The reconciliation statuses in the order the chart shows them (RCN-02, DSN-08). */
export const reconciliationStatuses = [
  'matches_estimate',
  'potential_underpayment',
  'potential_overpayment',
  'denied',
  'needs_review',
  'no_comparable_estimate',
  'unmatched',
] as const;

const statusNames: Readonly<Record<string, string>> = {
  denied: 'Denied',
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

/** Each status's kind (DSN-06): money that may be missing stands out most, then what else needs a look. */
export function reconciliationStatusKind(status: string): StatusKind {
  switch (status) {
    case 'matches_estimate':
      return 'good';
    case 'potential_underpayment':
    case 'denied':
      return 'critical';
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

/** One box of the summary (RCN-05): what its lines come to, in one figure and a few words. */
export interface Outcome {
  readonly status: string;
  readonly lines: number;
  readonly figure: string;
  readonly details: readonly string[];
}

/** One part of the bar over the boxes (DSN-08): a status's share of every line. */
export interface Share {
  readonly status: string;
  readonly percent: number;
}

/** Lines, or remittance claims not read, that no box can compare: a status and how many. */
export interface NotCompared {
  readonly status: string;
  readonly text: string;
}

type Totals = Schemas['ReconciliationTotals'];

/** A count with its word: "1 line", "2 lines". */
export function linesText(count: number): string {
  return `${count.toLocaleString('en-US')} ${count === 1 ? 'line' : 'lines'}`;
}

/** Which lines a page shows, of how many. */
export function positionText(first: number, shown: number, all: number): string {
  const last = first + shown - 1;
  return `${first === last ? '' : `${first.toLocaleString('en-US')} to `}${last.toLocaleString('en-US')} of ${all.toLocaleString('en-US')}`;
}

/** What the folded files hold: how many 835 files, and how many adjustments apart from any claim. */
export function filesText(files: number, adjustments: number): string {
  return (
    `${String(files)} ${files === 1 ? '835 file' : '835 files'}, ` +
    (adjustments === 0
      ? 'no provider-level adjustments'
      : `${String(adjustments)} provider-level ${adjustments === 1 ? 'adjustment' : 'adjustments'}`)
  );
}

/** A share in whole percent, rounded down, so 100% means all of them and 0% none. */
export function percentText(part: number, whole: number): string {
  const percent = Math.floor((100 * part) / whole);
  return percent === 0 && part > 0 ? 'Under 1%' : `${String(percent)}%`;
}

/** An amount without its sign: the words beside it say which way it differs. */
function size(value: string | number | null | undefined): string | null {
  return value === null || value === undefined ? null : moneyText(String(value).replace('-', ''));
}

/** Lines paid less or more than estimated: the Medicare payments' difference leads, or the allowed amounts' without any. */
function difference(
  status: string,
  of: Schemas['ReconciliationDifference'],
  way: 'less' | 'more',
): Outcome {
  const [lines, paid] = [Number(of.lines), Number(of.paymentLines)];
  const [payment, allowed] = [size(of.payment), size(of.allowed)];
  if (lines === 0) {
    return { status, lines, figure: 'None', details: [`No line was paid ${way} than estimated.`] };
  }
  if (payment === null) {
    return {
      status,
      lines,
      figure: allowed ?? '—',
      details: [`${linesText(lines)} allowed ${way} than estimated.`],
    };
  }
  return {
    status,
    lines,
    figure: payment,
    details: [
      `${way === 'less' ? 'Less' : 'More'} than Medicare was estimated to pay, on ${linesText(lines)}.`,
      ...(paid < lines ? [`The total is for the ${String(paid)} with a payment to compare.`] : []),
    ],
  };
}

/** The boxes, in the order a biller reads them; what is paid less and more is never set against each other (RCN-05). */
export function outcomes(totals: Totals): Outcome[] {
  const [compared, matches] = [Number(totals.compared), Number(totals.matches)];
  const [denied, estimated] = [Number(totals.denied.lines), Number(totals.denied.estimatedLines)];
  const expected = size(totals.denied.estimatedAllowed);
  return [
    {
      status: 'matches_estimate',
      lines: matches,
      figure: compared === 0 ? '—' : percentText(matches, compared),
      details: [
        compared === 0
          ? 'No line could be compared.'
          : `${matches.toLocaleString('en-US')} of the ${linesText(compared)} compared ${matches === 1 ? 'matches' : 'match'}.`,
      ],
    },
    difference('potential_underpayment', totals.underpaid, 'less'),
    difference('potential_overpayment', totals.overpaid, 'more'),
    {
      status: 'denied',
      lines: denied,
      figure: denied === 0 ? 'None' : linesText(denied),
      details:
        denied === 0
          ? ['No line was denied.']
          : [
              `${moneyText(totals.denied.charge)} billed.`,
              ...(expected === null
                ? []
                : [
                    `Medicare was estimated to allow ${expected}${estimated < denied ? ` for ${String(estimated)} of them` : ''}.`,
                  ]),
            ],
    },
  ];
}

/** One amount of a code in the table of codes to check, and what it stands for. */
export interface CodeAmount {
  readonly amount: string;
  readonly of: string;
}

/** One code to check (RCN-05): what its lines come to, each way apart; null where nothing differs that way. */
export interface CodeToCheck {
  readonly code: string;
  readonly description: string | null;
  readonly lines: number;
  readonly underpaid: CodeAmount | null;
  readonly overpaid: CodeAmount | null;
  readonly denied: CodeAmount | null;
}

/** How many codes to check show before Show all codes. */
export const codesShown = 5;

/**
 * The codes to check, the most money first, as the server orders them. None when one code is every line of the report:
 * the boxes then say all of it.
 */
export function codesToCheck(
  codes: readonly Schemas['ReconciliationCode'][],
  counts: readonly Schemas['ReconciliationStatusCount'][],
): CodeToCheck[] {
  const all = counts
    .filter((c) => c.kind !== 'skipped')
    .reduce((sum, c) => sum + Number(c.lines), 0);
  if (codes.length === 1 && Number(codes[0]?.lines) === all) {
    return [];
  }
  return codes.map((c) => ({
    code: c.code,
    description: c.description ?? null,
    lines: Number(c.lines),
    underpaid: codeDifference(c.underpaid),
    overpaid: codeDifference(c.overpaid),
    denied: codeDenied(c.denied),
  }));
}

function codeDifference(of: Schemas['ReconciliationDifference']): CodeAmount | null {
  const [lines, paid] = [Number(of.lines), Number(of.paymentLines)];
  if (lines === 0) {
    return null;
  }
  const payment = size(of.payment);
  return {
    amount: payment ?? size(of.allowed) ?? '—',
    of:
      `on ${linesText(lines)}` +
      (payment === null
        ? ', by the allowed amount'
        : paid < lines
          ? `, ${String(paid)} with a payment`
          : ''),
  };
}

/** What was billed for a code's denied lines, as the box gives it, so the column adds up to the box. */
function codeDenied(of: Schemas['ReconciliationDenied']): CodeAmount | null {
  const lines = Number(of.lines);
  return lines === 0 ? null : { amount: moneyText(of.charge), of: `billed on ${linesText(lines)}` };
}

/** Each part of the bar, in the boxes' order, the lines not compared last; none when there are no lines. */
export function shares(totals: Totals): Share[] {
  const parts = [
    ...outcomes(totals).map((o) => ({ status: o.status, lines: o.lines })),
    { status: 'not_compared', lines: Number(totals.notCompared) },
  ].filter((p) => p.lines > 0);
  const all = parts.reduce((sum, p) => sum + p.lines, 0);
  return parts.map((p) => ({ status: p.status, percent: (100 * p.lines) / all }));
}

/** Why lines were not compared, each a status that filters the table, counting claims not read apart. */
export function notCompared(
  counts: readonly Schemas['ReconciliationStatusCount'][],
): NotCompared[] {
  return ['needs_review', 'no_comparable_estimate', 'unmatched']
    .map((status) => {
      const rows = counts.filter((c) => c.status === status);
      const count = (skipped: boolean): number =>
        rows
          .filter((c) => (c.kind === 'skipped') === skipped)
          .reduce((n, c) => n + Number(c.lines), 0);
      const [lines, claims] = [count(false), count(true)];
      return {
        status,
        text: [
          lines > 0 ? linesText(lines) : '',
          claims > 0 ? `${String(claims)} ${claims === 1 ? 'claim' : 'claims'} not read` : '',
        ]
          .filter((t) => t !== '')
          .join(', '),
      };
    })
    .filter((n) => n.text !== '');
}

/**
 * Where a row's line is: its date and line number once matched, since the claim's own number names it on both sides;
 * else its place in the job or in the 835 files too, where the line has to be looked for.
 */
export function rowPlace(row: Schemas['ReconciliationResult']): string[] {
  const { priced, remittance: paid } = row;
  const day = priced?.dateOfService ?? paid?.from;
  if (priced && paid) {
    return [`${day ? `${day}, line` : 'Line'} ${String(priced.line)}`];
  }
  return [
    day ?? '',
    priced
      ? `${
          priced.file === null
            ? `Claim ${String(priced.claim)} of the job`
            : `Claim file ${String(priced.file)}, claim ${String(priced.fileClaim)}`
        }, line ${String(priced.line)}`
      : '',
    paid
      ? `835 file ${String(paid.file)}, claim ${String(paid.claim)}` +
        (paid.line === null || paid.line === undefined ? '' : `, line ${String(paid.line)}`)
      : '',
  ].filter((p) => p !== '');
}

/** The code with its modifiers, as priced, else as paid. */
export function rowCode(row: Schemas['ReconciliationResult']): string {
  const code = row.priced?.code ?? row.remittance?.code ?? '';
  const modifiers = row.priced?.modifiers ?? row.remittance?.modifiers ?? [];
  return [code, ...modifiers].join(' ').trim();
}

/** A row's comparisons, one table row each; a row with none still has its own. */
export function rowComparisons(
  row: Schemas['ReconciliationResult'],
): readonly (Schemas['Comparison'] | null)[] {
  const all = row.comparisons ?? [];
  return all.length > 0 ? all : [null];
}

/** Why a row has its status, and why its payment was not compared, each once; a denied line's status says it all. */
export function rowReasons(row: Schemas['ReconciliationResult']): string[] {
  const why = [
    ...(row.reasons ?? []),
    ...(row.comparisons ?? [])
      .map((c) => c.paymentNotCompared)
      .filter((r) => r !== null && r !== undefined),
  ];
  return [...new Set(why.filter((r) => r.reason !== 'denied_share_unknown').map((r) => r.text))];
}

/** What Medicare was estimated to pay, what it paid, and the difference, each a dash when there is none. */
export function paymentCells(
  row: Schemas['ReconciliationResult'],
  comparison: Schemas['Comparison'] | null,
): { readonly estimated: string; readonly paid: string; readonly difference: string } {
  return {
    estimated: moneyText(comparison?.estimatedPayment),
    paid: moneyText(comparison?.reportedPayment ?? row.remittance?.payment),
    difference: signed(comparison?.paymentDifference),
  };
}

/** A difference with its sign, plus or minus. */
function signed(value: string | number | null | undefined): string {
  return `${Number(value ?? 0) > 0 ? '+' : ''}${moneyText(value)}`;
}

/**
 * What Medicare allowed for the service beside its estimate, in words: it is why a payment differs, or shows that the
 * difference came after it. Nothing for a line that matches, for a payment taken back, whose amounts are negative, or
 * without an allowed amount on either side.
 */
export function allowedText(
  row: Schemas['ReconciliationResult'],
  comparison: Schemas['Comparison'] | null,
): string | null {
  const status = row.status.reason;
  const estimate = comparison?.estimatedAllowed ?? null;
  const allowed = comparison ? comparison.reportedAllowed : row.remittance?.allowed;
  if (status === 'matches_estimate' || Number(allowed ?? 0) < 0) {
    return null;
  }
  if (status === 'denied') {
    return estimate === null
      ? null
      : `Medicare allowed nothing for this service; the estimate is ${moneyText(estimate)}.`;
  }
  if (allowed === null || allowed === undefined) {
    return estimate === null ? null : `The estimated allowed amount is ${moneyText(estimate)}.`;
  }
  const by = comparison?.allowedDifference ?? null;
  if (estimate === null || by === null) {
    return (
      `Medicare allowed ${moneyText(allowed)} for this service` +
      (estimate === null ? '.' : `; the estimate is ${moneyText(estimate)}.`)
    );
  }
  if (Math.abs(Number(by)) > 0.01) {
    const way = Number(by) < 0 ? 'less' : 'more';
    return `Medicare allowed ${moneyText(allowed)} for this service, ${size(by) ?? ''} ${way} than the estimated ${moneyText(estimate)}.`;
  }
  return (
    `Medicare allowed ${moneyText(allowed)} for this service, as estimated` +
    (status === 'needs_review' ? '.' : '; the difference is in the adjustments after that.')
  );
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

/** An adjustment as reported: group and reason code, amount, and a meaning only where CMS documents one (RCN-03). */
export function adjustmentText(a: Schemas['ReportedAdjustment']): string {
  return `${a.group}-${a.reason} ${dollars(a.amount)}` + (a.meaning ? ` ${a.meaning}` : '');
}
