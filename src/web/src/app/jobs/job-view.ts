import type { Schemas } from '../api/api';
import {
  attentionText,
  denials,
  dollars as amountText,
  qpStatusName,
  settingName,
  systemName,
} from '../results/view';
import type { StatusKind } from '../shared/status';
import {
  type LineDraft,
  type LineField,
  type Worksheet,
  emptyWorksheet,
  newLine,
} from '../worksheet/model';

const stateNames: Readonly<Record<string, string>> = {
  complete: 'Complete',
  failed: 'Failed',
  queued: 'Waiting to price',
  rejected: 'Refused',
  review: 'Ready for review',
  running: 'Pricing',
  validating: 'Reading',
};

/** A count with what it counts, "claims" or "lines", in the singular for one (BULK-11). */
export function countOf(count: number, of: string): string {
  return `${String(count)} ${count === 1 && of.endsWith('s') ? of.slice(0, -1) : of}`;
}

const formatNames: Readonly<Record<string, string>> = {
  '837i': '837I outpatient file',
  '837p': '837P file',
  csv: 'CSV batch',
};

/** A job's file format in plain words (EDI-01, EDI-02). */
export function formatName(format: string): string {
  return formatNames[format] ?? format;
}

/** What a job is for, with its file: an estimate, or a payment checked against the claims it answers (RCN-01). */
export function jobName(job: Pick<Schemas['JobBody'], 'format' | 'remittances'>): string {
  return Number(job.remittances) > 0
    ? `Payment check, ${formatName(job.format)}`
    : formatName(job.format);
}

/** A job's state in plain words (BULK-01). */
export function stateName(state: string): string {
  return stateNames[state] ?? state;
}

export function stateKind(state: string): StatusKind {
  switch (state) {
    case 'complete':
      return 'neutral';
    case 'failed':
    case 'rejected':
      return 'critical';
    case 'review':
      return 'caution';
    default:
      return 'info';
  }
}

const statusNames: Readonly<Record<string, string>> = {
  denied: 'Denied',
  flagged: 'Flagged',
  noAllowedAmount: 'No allowed amount',
  paidAtCost: 'Paid at cost',
  priced: 'Priced',
  provisional: 'Priced with earlier rates',
  skipped: 'Skipped',
  unavailable: 'Estimate unavailable',
};

/** What came of a line, or what a claim was, as the summary and table name it. */
export function statusName(status: string): string {
  return statusNames[status] ?? status;
}

/** A line with an estimate but no allowed amount: "Priced" with a check would read as one that has it (ENG-09). */
function hasNoAmount(row: ResultRow): boolean {
  return row.allowed === '' && (row.status === 'priced' || row.status === 'provisional');
}

/** A results row's sign, beside its status. */
export function rowKind(row: ResultRow): StatusKind {
  return row.denied
    ? 'critical'
    : row.flagged || hasNoAmount(row)
      ? 'caution'
      : statusKind(row.atCost ? 'paidAtCost' : row.status);
}

/** One bar of the summary (DSN-08): a count, what it counts, and its share of them all. */
export interface Bar {
  readonly status: string;
  readonly of: 'lines' | 'claims';
  readonly count: number;
  readonly share: number;
}

/** The summary's bars: every line once, by what came of it, then the claims flagged and skipped (BULK-11). */
export function barsOf(summary: Schemas['JobSummary']): Bar[] {
  const share = (count: number, all: number | string): number =>
    (100 * count) / Math.max(Number(all), 1);
  return [
    ...summary.outcomes.map(({ outcome, lines }) => ({
      status: outcome,
      of: 'lines' as const,
      count: Number(lines),
      share: share(Number(lines), summary.linesRead),
    })),
    ...summary.counts
      .filter((c) => c.of === 'claims')
      .map((c) => ({
        status: c.status,
        of: 'claims' as const,
        count: Number(c.count),
        share: share(Number(c.count), summary.claimsRead),
      })),
  ];
}

/** How many claims were still flagged when they were priced. */
export function flaggedClaims(summary: Schemas['JobSummary']): number {
  return Number(summary.counts.find((c) => c.status === 'flagged')?.count ?? 0);
}

/** The longest reason a filter names whole. */
const longestChoice = 100;

/** A reason in a filter's list: its first sentence in plain words, cut where it is long; the code where it has none. */
export function reasonChoice(reason: { readonly reason: string; readonly text: string }): string {
  const first = /^.*?\.(?=\s|$)/.exec(reason.text)?.[0] ?? reason.text;
  const text = first.replace(/\.$/, '');
  if (text === '') {
    return reason.reason;
  }
  return text.length <= longestChoice
    ? text
    : `${text.slice(0, longestChoice).replace(/\s+\S*$/, '')}…`;
}

/**
 * A results row's status in plain words: its date basis when priced with earlier rates (ENG-12), and an input
 * edited in review (EXP-09). The date is apart, so that it never breaks.
 */
export function rowStatus(row: ResultRow): { name: string; asOf: string; marks: string } {
  // Medicare's coding edits deny it: priced, but at nothing (ENG-10), as the worksheet says on the line.
  const name = row.denied
    ? 'Denied'
    : hasNoAmount(row)
      ? 'No allowed amount'
      : statusName(row.atCost ? 'paidAtCost' : row.status);
  return {
    name: name + (row.pricedAsOf ? ', as of ' : ''),
    asOf: row.pricedAsOf,
    marks: (row.flagged ? ', flagged' : '') + (row.edited ? ', edited before pricing' : ''),
  };
}

/**
 * An incomplete total, with how many of its own lines have no amount; the lines with no estimate, which no total can
 * claim, are counted once above the totals (ENG-09).
 */
export function partial(excluded: number): string {
  return excluded === 0
    ? 'Partial: some lines have no estimate'
    : `Partial: ${countOf(excluded, 'lines')} ${excluded === 1 ? 'has' : 'have'} no amount`;
}

/** A decimal string as dollars, or nothing when there is no amount. */
export function dollars(value: string): string {
  return value === '' ? '' : amountText(value);
}

export function statusKind(status: string): StatusKind {
  switch (status) {
    case 'paidAtCost':
      return 'muted';
    case 'priced':
      return 'neutral';
    case 'provisional':
      return 'info';
    case 'flagged':
    case 'noAllowedAmount':
      return 'caution';
    default:
      return 'critical';
  }
}

const chargeReviewNames: Readonly<Record<string, string>> = {
  chargeAboveFeeSchedule: 'Charge above fee schedule',
  chargeAboveLimitingCharge: 'Charge above limiting charge',
  chargeBelowFeeSchedule: 'Charge below fee schedule',
  chargeEqualsFeeSchedule: 'Charge equals fee schedule',
  notCompared: 'Not compared',
};

export function chargeReviewName(status: string): string {
  return status === ''
    ? 'Not compared: estimate unavailable'
    : (chargeReviewNames[status] ?? status);
}

/** The table's row for a result line: the CSV download's columns, by the same names (BULK-11). */
export interface ResultRow {
  readonly key: string;
  readonly claim: number;
  readonly line: number;
  readonly controlNumber: string;
  readonly code: string;
  /** The code's primary description on the line's date (DESC-05). */
  readonly description: string;
  readonly modifiers: string;
  readonly units: string;
  readonly dateOfService: string;
  readonly zip: string;
  readonly state: string;
  readonly charge: string;
  readonly status: string;
  readonly reason: string;
  readonly flagged: boolean;
  /** Medicare's coding edits deny it, so its amounts are $0.00 and the reason says why. */
  readonly denied: boolean;
  /** A critical access hospital's own service, which has no price anywhere. */
  readonly atCost: boolean;
  readonly edited: boolean;
  readonly paymentSystem: string;
  /** The reference date of a provisional estimate (ENG-12); empty on the requested date. */
  readonly pricedAsOf: string;
  readonly allowed: string;
  /** Medicare payment and patient responsibility if the deductible is met and if not, as the CSV has them. */
  readonly medicareMet: string;
  readonly medicareNotMet: string;
  readonly patientMet: string;
  readonly patientNotMet: string;
  readonly chargeReview: string;
  readonly coverage: string;
  /** What could change the amounts or leave them incomplete, as the CSV has it (RES-04). */
  readonly attention: string;
}

/**
 * The estimate a job row shows, as the job's files do: the non-facility, not-qualifying alternative when a
 * line has several, labeled with its setting and status (open item 56).
 */
export function shownEstimate(
  estimates: readonly Schemas['EstimateBody'][] | null | undefined,
): Schemas['EstimateBody'] | undefined {
  if (!estimates?.length) return undefined;
  return (
    estimates.find(
      (e) =>
        (e.setting == null || e.setting === 'nonFacility') &&
        (e.qpStatus == null || e.qpStatus === 'notQp'),
    ) ?? estimates[0]
  );
}

export function resultRow(
  line: Schemas['JobLineResult'],
  ruleName: (rule: string) => string,
): ResultRow {
  const used = line.status === 'provisional' ? line.provisional : line.requested;
  // What decided a priced line comes before what its claim was flagged for, which would not have changed it. An input the
  // line lacks is what the flag asks for, and says better.
  const lacks = line.flag != null && line.reason?.reason === 'missing_input';
  const decided = line.status === 'unavailable' || lacks ? undefined : line.reason?.text;
  // A line without any amount shows no estimate, as in the CSV: its reason says why.
  const estimate = line.status === 'unavailable' ? undefined : shownEstimate(used?.estimates);
  const said = decided
    ? [decided, line.flag?.text]
    : [line.flag?.text ?? line.reason?.text ?? used?.unavailable?.text];
  // A state that is not the ZIP code's is a mistake in the claim, to correct before it is billed, so it never waits in a
  // column the page leaves out.
  const texts = [...said, estimate?.attention.find((a) => a.reason === 'zip_state_differs')?.text];
  const reason = [...new Set(texts.filter((t) => t))].join(' ');
  // An amount for one deductible case, or the amount itself when it does not depend on the deductible, as the CSV.
  const amount = (kind: string, deductible?: 'met' | 'notMet'): string => {
    const found = estimate?.amounts[kind];
    if (!found) return '';
    const scenario = deductible
      ? found.scenarios?.find((s) => s.deductible === deductible)?.value
      : undefined;
    return scenario ?? found.value ?? '';
  };
  return {
    key: `${String(line.claim)}.${String(line.line)}`,
    claim: Number(line.claim),
    line: Number(line.line),
    controlNumber: line.controlNumber ?? '',
    code: line.input.code ?? '',
    description: line.description ?? '',
    modifiers: (line.input.modifiers ?? []).join(' '),
    units: line.input.units ?? '',
    dateOfService: line.input.dateOfService ?? '',
    zip: line.input.zip ?? '',
    state: line.input.state ?? '',
    charge: line.input.charge ?? '',
    status: line.status,
    reason,
    flagged: !!line.flag,
    denied: denials.has(line.reason?.reason ?? ''),
    atCost: line.status === 'unavailable' && line.reason?.reason === 'cost_based',
    edited: line.editedBeforePricing ?? false,
    paymentSystem: estimate
      ? systemName(estimate.paymentSystem) +
        (estimate.setting ? `, ${settingName(estimate.setting)}` : '') +
        (estimate.qpStatus ? `, ${qpStatusName(estimate.qpStatus)}` : '')
      : '',
    pricedAsOf: line.status === 'provisional' ? (used?.dateBasis.date ?? '') : '',
    allowed: amount('allowed'),
    medicareMet: amount('medicarePayment', 'met'),
    medicareNotMet: amount('medicarePayment', 'notMet'),
    patientMet: amount('patientResponsibility', 'met'),
    patientNotMet: amount('patientResponsibility', 'notMet'),
    // Not compared says why, as the worksheet does: no charge, or a zero charge (CHG-02).
    chargeReview: estimate
      ? estimate.facts.chargeReview.status === 'notCompared'
        ? estimate.facts.chargeReview.reason.text
        : chargeReviewName(estimate.facts.chargeReview.status)
      : '',
    coverage: used?.coverage?.text ?? '',
    // Whole sentences, each after the checks it is about, without the one the reason beside it says already.
    attention: [
      ...(used?.coverage?.notCovered && !estimate ? ['Not covered.'] : []),
      ...[...(used?.attention ?? []), ...(estimate?.attention ?? [])]
        .filter((a) => !texts.includes(a.text))
        .map((a) => attentionText(a, ruleName)),
    ].join(' '),
  };
}

/** Pricing choices review offers: rental month and patients, which no file carries (ADR 0009). */
export type Choice = 'rentalMonth' | 'patients';

/** Whether a claim's lines are paid by the hospital's CCN: a hospital outpatient department's are, a critical access hospital's not (EDI-02). */
export function asksCcn(claim: Schemas['JobClaimBody']): boolean {
  return claim.lines.some((l) => l.fields.setting === 'outpatientHospital');
}

/** The CCN of the hospital a claim's lines have, or nothing. */
export function ccnOf(claim: Schemas['JobClaimBody']): string {
  return claim.lines.find((l) => l.fields.ccn)?.fields.ccn ?? '';
}

/** The choices a claim's review form shows: those a line is flagged for, can take or already has, in a fixed order. */
export function choices(claim: Schemas['JobClaimBody']): Choice[] {
  return (['rentalMonth', 'patients'] as const).filter((choice) =>
    claim.lines.some(
      (l) =>
        l.flag?.input === choice ||
        (l.fields[choice] ?? null) !== null ||
        (choice === 'rentalMonth' && (l.fields.rentalRule ?? null) !== null),
    ),
  );
}

const providerNames: Record<string, string> = {
  physician: 'physician',
  physicianAssistant: 'physician assistant',
  nursePractitioner: 'nurse practitioner',
  clinicalNurseSpecialist: 'clinical nurse specialist',
  certifiedNurseMidwife: 'certified nurse-midwife',
  clinicalSocialWorker: 'clinical social worker',
  clinicalPsychologist: 'clinical psychologist',
  marriageAndFamilyTherapist: 'marriage and family therapist',
  mentalHealthCounselor: 'mental health counselor',
};

type ClaimLine = Schemas['JobClaimBody']['lines'][number];

/** The value every line of a claim has, or an empty string when they differ or none has one. */
function shared(
  claim: Schemas['JobClaimBody'],
  value: (l: ClaimLine) => string | null | undefined,
): string {
  const values = new Set(claim.lines.map((l) => value(l) ?? ''));
  return values.size === 1 ? [...values][0] : '';
}

/** The claim with only the lines the worksheet may price: not those the job cannot price as read (EDI-07). */
function priceable(claim: Schemas['JobClaimBody']): Schemas['JobClaimBody'] {
  return { ...claim, lines: claim.lines.filter((l) => !l.restriction) };
}

/**
 * What to tell before a claim opens in the worksheet when some of its lines cannot be priced as they were read, such as
 * minutes or days (EDI-07): those stay out, whatever review edited, so the worksheet never prices them as units. Null
 * when there are none.
 */
export function restrictedLines(claim: Schemas['JobClaimBody']): string | null {
  const told = claim.lines
    .filter((l) => l.restriction)
    .map(
      (l) =>
        `Line ${String(l.line)} of claim ${String(claim.claim)} stays out of the worksheet: ${lowerFirst(l.restriction?.text ?? '')}`,
    );
  return told.length === 0 ? null : told.join(' ');
}

function lowerFirst(text: string): string {
  return text.charAt(0).toLowerCase() + text.slice(1);
}

/**
 * What to tell before a claim opens in the worksheet when the job priced its lines as more than one provider type
 * (EDI-01) or at more than one physician fee schedule rate (ADJ-01): the worksheet has one of each, so its estimate
 * can differ from the job's. Null when the lines agree.
 */
export function mixedProviderTypes(read: Schemas['JobClaimBody']): string | null {
  const claim = priceable(read);
  const types = new Set(claim.lines.map((l) => l.fields.providerType ?? ''));
  const settings = new Set(claim.lines.map((l) => l.fields.setting ?? ''));
  if (types.size < 2 && settings.size < 2) {
    return null;
  }
  const typeOf = (l: ClaimLine) =>
    providerNames[l.fields.providerType ?? ''] ?? 'physician (assumed)';
  const rateOf = (l: ClaimLine) =>
    l.fields.setting ? settingName(l.fields.setting).toLowerCase() : 'both rates';
  const told: string[] = [];
  if (types.size > 1) {
    const lines = claim.lines.map((l) => `line ${String(l.line)} as ${typeOf(l)}`).join(', ');
    told.push(
      `The job priced claim ${String(claim.claim)}'s lines as different provider types: ${lines}. The worksheet prices every line as one provider type, physician unless you choose another.`,
    );
  }
  if (settings.size > 1) {
    const lines = claim.lines.map((l) => `line ${String(l.line)} at ${rateOf(l)}`).join(', ');
    told.push(
      `${told.length === 0 ? `Claim ${String(claim.claim)}'s` : 'Its'} places of service set different rates: ${lines}. The worksheet prices every line in one setting, and shows both rates until you choose one.`,
    );
  }
  return `${told.join(' ')} So its estimate can differ from the job's.`;
}

/**
 * A claim as a worksheet (BULK-01, WS-05): a separate estimate, kept in page memory, with every value that came from
 * the upload marked, so it is never saved in the browser and Ask offers only general questions.
 */
export function claimWorksheet(
  read: Schemas['JobClaimBody'],
  qpStatus: string | null = null,
): Worksheet {
  const claim = priceable(read);
  const lines: LineDraft[] = claim.lines.map(({ fields }) => {
    const values: Partial<Record<LineField, string>> = {
      code: fields.code ?? '',
      dateOfService: fields.dateOfService ?? '',
      units: fields.units ?? '',
      zip: fields.zip ?? '',
      charge: fields.charge ?? '',
    };
    const modifiers = fields.modifiers ?? [];
    const marked = [
      ...(Object.entries(values) as [LineField, string][])
        .filter(([, v]) => v !== '')
        .map(([k]) => k),
      ...(modifiers.length > 0 ? (['modifiers'] as const) : []),
    ];
    // Review choices are the user's own, so they are not marked (ADR 0009).
    return newLine({
      ...values,
      modifiers,
      rentalMonth: fields.rentalMonth?.toString() ?? '',
      patients: fields.patients?.toString() ?? '',
      uploadMarked: marked,
    });
  });
  const state = claim.lines.find((l) => !l.fields.zip && l.fields.state)?.fields.state ?? '';
  // An 837I claim is the hospital's (EDI-02): its setting, and the CCN matched from its billing provider's NPI.
  const setting = shared(claim, (l) => l.fields.setting);
  const ccn = ccnOf(claim);
  // An 837P rendering provider's taxonomy (EDI-01): the worksheet has one provider type, so it is set only when every
  // line has the same one; otherwise the worksheet keeps its default, as a request without one does.
  const providerType = shared(claim, (l) => l.fields.providerType);
  return {
    ...emptyWorksheet,
    lines,
    state,
    setting,
    ccn,
    providerType,
    // Chosen for the job, not read from the upload, so it is not marked.
    qpStatus: qpStatus ?? '',
    uploadMarked: [
      ...(state === '' ? [] : (['state'] as const)),
      ...(setting === '' ? [] : (['setting'] as const)),
      ...(ccn === '' ? [] : (['ccn'] as const)),
      ...(providerType === '' ? [] : (['providerType'] as const)),
    ],
  };
}
