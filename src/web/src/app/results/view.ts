import type { Schemas } from '../api/api';
import { releaseText, sourceText } from '../shared/source-text';
import type { Deductible } from '../worksheet/model';
import { billerOf } from './step-links';

export type Line = Schemas['LineBodyResult'];
export type Estimate = Schemas['EstimateBody'];
type Total = Schemas['TotalBody'];
type Source = Schemas['SourceBody'];

/** Dollars from a decimal string, without rounding: "1234.5" becomes "$1,234.50", "-20.00" becomes "−$20.00". */
export function dollars(value: string): string {
  const negative = value.startsWith('-');
  const [whole, cents = ''] = (negative ? value.slice(1) : value).split('.');
  const text = `$${whole.replace(/\B(?=(\d{3})+(?!\d))/g, ',')}.${cents.padEnd(2, '0')}`;
  return negative ? `−${text}` : text;
}

/** The rules that take a line's fee schedule amount down to what Medicare allows, in the order its math applies them. */
export function cutBy(estimate: Estimate): string[] {
  const { feeSchedule, allowed } = estimate.amounts as Partial<Estimate['amounts']>;
  if (
    !feeSchedule?.value ||
    !allowed?.value ||
    Number(allowed.value) >= Number(feeSchedule.value)
  ) {
    return [];
  }
  const steps = estimate.trace ?? [];
  const comesTo = (amount: string) => (s: (typeof steps)[number]) =>
    s.result.format === 'dollars' &&
    Number(s.result.value).toFixed(2) === Number(amount).toFixed(2);
  const from = steps.findIndex(comesTo(feeSchedule.value));
  const to = steps.findIndex((s, i) => i > from && comesTo(allowed.value ?? '')(s));
  return from < 0 || to < 0
    ? []
    : [
        ...new Set(
          steps
            .slice(from + 1, to + 1)
            .filter((s) => s.rule !== steps[from].rule)
            .map((s) => s.rule),
        ),
      ];
}

/** A change as its sign and size: up with a plus, down with a minus, and neither when nothing changed. */
export function signed(value: string, text: (size: string) => string): string {
  const size = value.replace('-', '');
  const sign = Number(value) === 0 ? '' : value.startsWith('-') ? '−' : '+';
  return `${sign}${text(size)}`;
}

/** Exact cents from a decimal string with at most two decimal places, or null. */
export function cents(value: string | null | undefined): bigint | null {
  const match = /^(-?)(\d+)(?:\.(\d{1,2}))?$/.exec(value ?? '');
  if (!match) {
    return null;
  }
  const amount =
    BigInt(match[2]) * 100n + BigInt(((match[3] as string | undefined) ?? '').padEnd(2, '0'));
  return match[1] ? -amount : amount;
}

/** The four amounts, in the order every result shows them (RES-06). */
export const amountKinds = [
  'feeSchedule',
  'allowed',
  'medicarePayment',
  'patientResponsibility',
] as const;
export type AmountKind = (typeof amountKinds)[number];

/** The totals the result shows first; the fee schedule amount is shown per line. */
export const totalKinds = ['allowed', 'medicarePayment', 'patientResponsibility'] as const;

const amountNames: Readonly<Record<string, string>> = {
  allowed: 'Allowed amount',
  feeSchedule: 'Fee schedule amount',
  medicarePayment: 'Estimated Medicare payment',
  patientResponsibility: 'Estimated patient responsibility',
};

const fillNames: Readonly<Record<string, string>> = {
  code: 'code',
  description: 'description',
  priceReference: 'provider price',
  rate: 'rate',
};

/** What a web lookup fills, in words: "description and rate" (AI-04). */
export function fillsText(fills: readonly string[]): string {
  const names = fills.map((f) => fillNames[f] ?? f);
  return names.length > 1
    ? `${names.slice(0, -1).join(', ')} and ${names.at(-1) ?? ''}`
    : (names[0] ?? '');
}

export function amountName(kind: string): string {
  return amountNames[kind] ?? kind;
}

const scenarioNames: Readonly<Record<string, string>> = {
  met: 'If the deductible is met',
  notMet: 'If none of the deductible is paid',
};

const years = (dates: readonly string[]) => [...new Set(dates.map((d) => d.slice(0, 4)))].sort();

/**
 * What was entered for the Part B deductible of each year the dates fall in, said once above the amounts as the
 * unknown deductible is (ADJ-07). An entered balance is drawn by the lines in date order (ENG-09), those of a facility's
 * claim before the others' where there are several claims (PS-04).
 */
export function enteredDeductibles(
  dates: readonly string[],
  entered: Readonly<Record<string, Deductible>>,
  first = '',
): string[] {
  const order = first
    ? `The lines on the ${first}’s claim pay it first, then the others, each in date order.`
    : 'The lines pay it first, in date order.';
  return years(dates).flatMap((year) => {
    const d = entered[year] as Deductible | undefined;
    switch (d?.status) {
      case 'met':
        return [`Part B deductible for ${year}: met, as entered.`];
      case 'notMet':
        return [`Part B deductible for ${year}: none of it paid, as entered. ${order}`];
      case 'partlyMet':
        return [
          `Part B deductible for ${year}: ${dollars(d.remaining)} left, as entered. ${order}`,
        ];
      default:
        return [];
    }
  });
}

/** Whose claim takes the deductible before the others: "hospital" or "surgery center"; empty where there is one claim (PS-04). */
export function deductibleFirst(group: Group): string {
  const first = group.entries.filter(({ estimate }) =>
    estimate.facts.defaults.some((d) => d.reason === 'default_deductible_payee'),
  );
  return first.length === 0
    ? ''
    : first.some(({ line }) => line.input.setting === 'asc')
      ? 'surgery center'
      : 'hospital';
}

/** The first year the dates fall in whose deductible was not entered, for Enter the deductible; null when none. */
export function unknownDeductibleYear(
  dates: readonly string[],
  entered: Readonly<Record<string, Deductible>>,
): string | null {
  return (
    years(dates).find(
      (year) =>
        (entered[year] as Deductible | undefined)?.status === undefined ||
        entered[year].status === 'unknown',
    ) ?? null
  );
}

export function scenarioName(deductible: string | null): string {
  return deductible === null ? 'As entered' : (scenarioNames[deductible] ?? deductible);
}

const systemNames: Readonly<Record<string, string>> = {
  ambulance: 'Ambulance',
  anesthesia: 'Anesthesia',
  asc: 'Ambulatory surgical center',
  'clinical-lab': 'Clinical laboratory tests',
  dmepos: 'DMEPOS',
  opps: 'Hospital outpatient department',
  'part-b-drugs': 'Part B drugs',
  'physician-fee-schedule': 'Physician fee schedule',
  'vaccine-administration': 'Vaccine administration',
};

const dataTexts: Readonly<Partial<Record<string, string>>> = {
  askAdmin:
    'Medicare data for this date is published but not loaded, and your account cannot load it. Ask an Admin to load it.',
  loading: 'Medicare data for this date is loading. Reprice when it is ready.',
  needsAdminReview: "Medicare data for this date needs an Admin's review before it can be used.",
  notPublishedYet: 'Medicare data for this date is not published yet.',
};

/** What the catalog says about the data a line needs (ING-23); empty where a next step says it. */
export function dataText(outcome: string | null | undefined): string {
  return (outcome && dataTexts[outcome]) || '';
}

/**
 * The payment systems a supplied rate can be for, by ID. A supplied rate is for one unit, and an anesthesia line's
 * units are minutes, so anesthesia takes none (ENG-13).
 */
export const paymentSystems: readonly string[] = Object.keys(systemNames)
  .filter((s) => s !== 'anesthesia')
  .sort();

/** A payment system's plain-language name. */
export function systemName(system: string): string {
  return systemNames[system] ?? system;
}

const geographyNames: Readonly<Record<string, string>> = {
  local: 'Priced for the location entered',
  national: 'National amount, because no ZIP code was entered',
  uniform: 'Same amount in every location',
};

export function geographyName(basis: string): string {
  return geographyNames[basis] ?? basis;
}

/** What place an estimate is for: a hospital's own rate can differ from the area's that stands in for it (PS-06). */
function placeOf(estimate: Schemas['EstimateBody']): string {
  return estimate.facts.defaults.some((d) => areaOnly.includes(d.reason))
    ? 'Estimated for the area, because no hospital was chosen'
    : geographyName(estimate.facts.geographicBasis);
}

const areaOnly: readonly string[] = ['area_wage_index', 'hospital_not_known'];

const checkWords: Readonly<Record<string, string>> = {
  checked: 'Checked',
  partiallyChecked: 'Partially checked',
  skipped: 'Skipped',
};

export function checkWord(status: string): string {
  return checkWords[status] ?? status;
}

/** "a", "a and b", "a, b and c". */
export function listing(items: readonly string[]): string {
  return items.length <= 1
    ? (items[0] ?? '')
    : `${items.slice(0, -1).join(', ')} and ${items.at(-1) ?? ''}`;
}

/** "1 of 1 line", "1 of 2 lines": a count of lines out of a total. */
export function linesOf(count: number, total: number | string): string {
  return `${String(count)} of ${String(total)} ${Number(total) === 1 ? 'line' : 'lines'}`;
}

/** The note every reference label ends with (PS-10, PS-11). */
export const referenceNote = 'Reference only, excluded from Medicare totals';

/**
 * A reference's label split so its note shows once, as a status: "CMS reference amount · ... · Reference only,
 * excluded from Medicare totals" gives the text before the note and the note. A label without it ("CMS reference
 * amount unavailable") has no note.
 */
export function referenceLabel(text: string): { text: string; note: string | null } {
  const suffix = ` · ${referenceNote}`;
  return text.endsWith(suffix)
    ? { text: text.slice(0, -suffix.length), note: referenceNote }
    : { text, note: null };
}

/** "Line 1", "Lines 1 and 2". */
export function lineNames(ids: readonly string[]): string {
  return `${ids.length === 1 ? 'Line' : 'Lines'} ${listing(ids)}`;
}

/** Why a line has no amount, in a few words; its details say more, and how to change it. */
export interface NoAmount {
  readonly text: string;
  /** Not covered, or something the person can enter or correct; null for the rest. */
  readonly mark: 'critical' | 'caution' | null;
}

const because = (text: string, mark: NoAmount['mark'] = null): NoAmount => ({ text, mark });

/** What a line lacks, by the field that takes it. */
const needs: ReadonlyMap<string, string> = new Map([
  ['cbsa', 'Needs a location'],
  ['ccn', 'Needs the CCN'],
  ['lines', 'Needs another line'],
  ['modifiers', 'Needs a modifier'],
  ['patients', 'Needs the patient count'],
  ['rentalMonth', 'Needs the rental month'],
  ['setting', 'Needs place of service'],
  ['units', 'Needs the units'],
  ['zip', 'Needs a ZIP code'],
]);
/** What to check when it is not something missing but something entered that leaves a line without an amount. */
const checks: ReadonlyMap<string, string> = new Map([
  ['cbsa', 'Check the CBSA'],
  ['ccn', 'Check the CCN'],
  ['code', 'Check the code'],
  ['dateOfService', 'Check the date'],
  ['modifiers', 'Check the modifiers'],
  ['participation', 'Check the assignment'],
  ['rentalMonth', 'Check the rental month'],
  ['setting', 'Check place of service'],
  ['units', 'Check the units'],
  ['zip', 'Check the ZIP code'],
]);

const noRate = new Set([
  'by_report',
  'contractor_priced',
  'individual_consideration',
  'location_not_published',
  'modifiers_not_published',
  'no_amount_published',
  'no_rate_listed',
  'paid_at_cost',
  'priced_by_report',
  'rural_amount_only',
]);
/** What a critical access hospital is paid its cost for (PS-01). */
const atCost = 'cost_based';
/** The code itself is wrong for the date, whatever step its reason offers. */
const wrongCode = new Set(['code_ended', 'code_not_yet', 'code_unknown']);
const notSeparate = new Set(['no_separate_payment']);
const notLoaded = new Set([
  'no_data_for_date',
  'no_dataset_for_date_or_setting',
  'observed_after_cutoff',
  'source_held',
  'still_loading',
]);
const notPaid = new Set([
  'drug_not_payable',
  'medicare_does_not_pay',
  'no_mileage_after_death',
  'opps_not_paid',
  'rental_ended',
]);

/** Whether Medicare pays a critical access hospital its cost for all of a line, so there is nothing to enter or to wait for (PS-01). */
export function paidAtCost(line: Line): boolean {
  return line.estimates.length > 0
    ? line.estimates.every((e) => whyNoAmount(line, e).text === 'Paid at cost')
    : line.unavailable?.reason === atCost;
}

const settled = new Set(['Not covered', 'Not paid', 'Not paid separately']);

/** Whether a reason for no amount is final: Medicare pays nothing, whatever is entered. */
export const isSettled = (why: string): boolean => settled.has(why);

/** Whether Medicare pays nothing for any of a line, whatever is entered for it. */
export function paysNoPart(line: Line): boolean {
  return line.estimates.length > 0
    ? line.estimates.every((e) => !allows(e) && settled.has(whyNoAmount(line, e).text))
    : settled.has(whyNoAmount(line).text);
}

/** Whether Medicare pays nothing for any line of one of the claims. */
export function claimPaysNothing(claim: Claim): boolean {
  const entries = claim.groups.flatMap((g) => g.entries);
  return (
    entries.length > 0 &&
    entries.every(
      ({ line, estimate }) => !allows(estimate) && settled.has(whyNoAmount(line, estimate).text),
    )
  );
}

/** Why a line has no amount: CMS's own label first (CODE-06), then the reason and whether an entry changes it (RES-04). */
export function whyNoAmount(line: Line, estimate?: Estimate): NoAmount {
  // The rate comes before what is allowed of it, so what it lacks is what to enter first.
  const { feeSchedule, allowed } = (estimate?.amounts ?? {}) as Partial<Estimate['amounts']>;
  const reason =
    (estimate ? (feeSchedule?.reason ?? allowed?.reason) : line.unavailable)?.reason ?? '';
  return whyOf(
    line,
    reason,
    [...line.attention, ...(estimate?.attention ?? [])]
      .filter((item) => item.reason === reason)
      .flatMap((item) => item.nextSteps),
  );
}

/** The same for a claim Medicare gives no amount at all: the answer is about its one line. */
export const whyUnpriced = (answer: Schemas['UnpricedBody']): NoAmount =>
  whyOf(answer, answer.reason, answer.nextSteps);

function whyOf(
  about: Pick<Line, 'coverage' | 'data'>,
  reason: string,
  steps: readonly Schemas['NextStepBody'][],
): NoAmount {
  if (about.coverage?.notCovered) {
    return because('Not covered', 'critical');
  }
  if (reason === atCost) {
    return because('Paid at cost');
  }
  if (noRate.has(reason)) {
    return because('No published rate');
  }
  if (notLoaded.has(reason)) {
    return because(
      about.data?.outcome === 'notPublishedYet' ? 'Not published yet' : 'Prices not loaded',
    );
  }
  if (wrongCode.has(reason)) {
    return because('Check the code', 'caution');
  }
  if (notSeparate.has(reason)) {
    return because('Not paid separately');
  }
  if (notPaid.has(reason)) {
    return because('Not paid');
  }
  const entry = steps.find((step) => step.action === 'enterInput');
  return entry
    ? because(entryText(reason, entry.parameter ?? ''), 'caution')
    : because('No amount');
}

/** "Needs a modifier", "Check the modifiers": what to enter or correct for a line to have an amount. */
function entryText(reason: string, field: string): string {
  switch (reason) {
    case 'missing_input':
    case 'setting_needed':
      return needs.get(field) ?? 'Needs more details';
    case 'zip_needs_plus_four':
      return 'Needs full ZIP code';
    // Its field is the modifier that says so, but what it lacks is the line for the amount given.
    case 'discarded_drug_unpaired':
      return 'Needs another line';
    default:
      return checks.get(field) ?? 'Check the line';
  }
}

/** Words that can break only once, near their middle, so that on a phone they take two lines and no more. */
export function inTwo(text: string): string {
  const words = text.split(' ');
  const halves = words.map((_, i) =>
    [words.slice(0, i), words.slice(i)].map((w) => w.join('\u00a0')),
  );
  const longer = ([a, b]: string[]) => Math.max(a.length, b.length);
  return halves
    .reduce((best, half) => (longer(half) < longer(best) ? half : best))
    .filter((half) => half !== '')
    .join(' ');
}

/** "Without line 2: not covered. Without line 3: needs a ZIP code": the lines a claim's total leaves out, and why; empty for none. */
export function withoutText(total: Pick<ClaimTotal, 'without'>): string {
  return [...new Set(total.without.map((l) => l.why.text))]
    .map((why) => {
      const ids = total.without.filter((l) => l.why.text === why).map((l) => l.id);
      return `Without ${lineNames(ids).toLowerCase()}: ${why.charAt(0).toLowerCase()}${why.slice(1)}`;
    })
    .join('. ');
}

/**
 * One payment system's payments to one payee, with the setting and qualifying APM participant status where they change
 * the amount: its totals and the line estimates under it (RES-06, ADJ-10, PS-04).
 */
export interface Group {
  readonly key: string;
  /** Its place among its payment system's groups, so an answer that swaps one rate for another changes the amounts in place. */
  readonly slot: string;
  readonly system: string;
  /** Who is paid at a facility with a claim of its own: clinician, facility or supplier; null elsewhere. */
  readonly payee: string | null;
  readonly setting: string | null;
  readonly qpStatus: string | null;
  readonly totals: ReadonlyMap<string, Total>;
  readonly entries: readonly {
    readonly line: Line;
    readonly estimate: Estimate;
    /** The federal cut, where the shares are those of an answer (ADJ-07); its steps say it otherwise. */
    readonly cut?: Schemas['AmountBody'];
  }[];
}

/**
 * Whether an answer left open changes an amount, so that it is worth asking for: not where both come to the same, as when
 * Medicare denies the only lines it matters to.
 */
export function decides(
  all: readonly Group[],
  field: 'setting' | 'qpStatus',
  [one, other]: readonly [string, string],
): boolean {
  const rest = field === 'setting' ? 'qpStatus' : 'setting';
  const says = (g: Group): string =>
    totalKinds
      .map((kind) => {
        const total = g.totals.get(kind);
        return total ? amountText(shownValue(total)) : '';
      })
      .join('|');
  // With no amount either way, only another reason is worth an answer, such as an entry one of them still needs.
  const reasons = (g: Group): string =>
    lacking(g)
      .map((l) => `${l.line} ${l.texts.join(' ')}`)
      .join('|');
  return all
    .filter((g) => g[field] === one)
    .some((g) =>
      all.some(
        (o) =>
          o[field] === other &&
          o.system === g.system &&
          o.payee === g.payee &&
          o[rest] === g[rest] &&
          (hasAmount(g) && hasAmount(o)
            ? says(o) !== says(g)
            : hasAmount(g) || hasAmount(o) || reasons(o) !== reasons(g)),
      ),
    );
}

/** Estimates grouped by payment system, payee, setting and qualifying status, in the order the totals come. */
export function groups(lines: readonly Line[], totals: readonly Total[]): Group[] {
  type Of = {
    paymentSystem: string;
    payee?: string | null;
    setting?: string | null;
    qpStatus?: string | null;
  };
  const key = (of: Of) =>
    [of.paymentSystem, of.payee, of.setting, of.qpStatus].map((v) => v ?? '').join('|');
  const found = new Map<
    string,
    {
      system: string;
      payee: string | null;
      setting: string | null;
      qpStatus: string | null;
      totals: Map<string, Total>;
      entries: Group['entries'][number][];
    }
  >();
  const group = (of: Of) => {
    const k = key(of);
    let g = found.get(k);
    if (!g) {
      g = {
        system: of.paymentSystem,
        payee: of.payee ?? null,
        setting: of.setting ?? null,
        qpStatus: of.qpStatus ?? null,
        totals: new Map(),
        entries: [],
      };
      found.set(k, g);
    }
    return g;
  };
  for (const total of totals) {
    group(total).totals.set(total.amount, total);
  }
  for (const line of lines) {
    for (const estimate of line.estimates) {
      // Each setting with each status of a payment system has its own group. An estimate belongs with each its line
      // has no estimate for: one for which the setting or status does not matter, or a line whose setting or status
      // was entered, as the totals count it (ADJ-10, PS-04).
      const system = totals.filter(
        (t) =>
          t.paymentSystem === estimate.paymentSystem &&
          (t.payee ?? null) === (estimate.payee ?? null),
      );
      const own = line.estimates.filter(
        (o) =>
          o.paymentSystem === estimate.paymentSystem &&
          (o.payee ?? null) === (estimate.payee ?? null),
      );
      const values = (of: (o: Of) => string | null | undefined) => {
        const found = [...new Set(system.map((t) => of(t) ?? null).filter((v) => v !== null))];
        return found.length > 0 ? found : [null];
      };
      const fits = (of: (o: Of) => string | null | undefined, value: string | null) =>
        (of(estimate) ?? null) === null ||
        (of(estimate) ?? null) === value ||
        !own.some((o) => (of(o) ?? null) === value);
      const settings = values((o) => o.setting).filter((v) => fits((o) => o.setting, v));
      const statuses = values((o) => o.qpStatus).filter((v) => fits((o) => o.qpStatus, v));
      for (const setting of settings.length > 0 ? settings : [estimate.setting ?? null]) {
        for (const qpStatus of statuses.length > 0 ? statuses : [estimate.qpStatus ?? null]) {
          group({ ...estimate, setting, qpStatus }).entries.push({ line, estimate });
        }
      }
    }
  }
  const before = new Map<string, number>();
  return distinct([...found].map(([k, g]) => ({ key: k, slot: '', ...g }))).map((g) => {
    const n = before.get(g.system) ?? 0;
    before.set(g.system, n + 1);
    return { ...g, slot: `${g.system}|${String(n)}` };
  });
}

/**
 * The groups without those that repeat another: where no amount of a line and nothing said about it depends on the place or
 * on the clinician's status, as for an annual wellness visit in an office or a facility, there is one, and it names neither.
 * One line that a charge caps at the same amount keeps both, since each has a rate of its own; one Medicare pays nothing
 * for does not, as its rate decides nothing.
 */
function distinct(all: readonly Group[]): Group[] {
  let kept = [...all];
  for (const [field, one, other] of [
    ['setting', 'nonFacility', 'facility'],
    ['qpStatus', 'notQp', 'qp'],
  ] as const) {
    const paid = (g: Group) => `${g.system}|${g.payee ?? ''}`;
    const lines = (g: Group) =>
      g.entries
        .map(({ line, estimate }) => {
          const { feeSchedule, allowed } = estimate.amounts as Partial<Estimate['amounts']>;
          const paid = allowed ? amountText(allowed) : '';
          if (allowed && (allowed.status === 'unavailable' || cents(allowed.value) === 0n)) {
            return `${line.id} ${paid} ${allowed.reason?.text ?? ''}`;
          }
          // The clinician's own conversion factor is what the status is about, so it does not tell two estimates apart.
          const notes = estimate.facts.defaults
            .filter((d) => d.reason !== 'qp_estimate' && d.reason !== 'not_qp_estimate')
            .map((d) => d.text);
          return [line.id, paid, feeSchedule ? amountText(feeSchedule) : '', ...notes].join(' ');
        })
        .join('|');
    const rest = field === 'setting' ? 'qpStatus' : 'setting';
    for (const system of new Set(kept.map(paid))) {
      const own = kept.filter((g) => paid(g) === system);
      const [first, second] = [one, other].map((v) => own.filter((g) => g[field] === v));
      const same =
        first.length > 0 &&
        first.length === second.length &&
        first.every((g) => second.some((o) => o[rest] === g[rest] && lines(o) === lines(g))) &&
        !decides(own, field, [one, other]);
      if (same) {
        kept = kept
          .filter((g) => !second.includes(g))
          .map((g) => (first.includes(g) ? { ...g, [field]: null } : g));
      }
    }
  }
  return kept;
}

/** An amount of the whole claim, or its range where the setting, the clinician or the deductible decides. */
export interface Span {
  readonly low: string;
  readonly high: string;
}

/** What the whole claim comes to (WS-09). */
export interface ClaimTotal {
  readonly allowed: Span;
  /** How many fee schedules it adds up; one with no amount is not among them. */
  readonly schedules: number;
  /** Whether an answer about the setting or the clinician decides between several amounts. */
  readonly choice: boolean;
  /** Whether such an answer narrows who pays it. */
  readonly narrows: boolean;
  /** Who pays it, where every payment system's split adds up to its allowed amount. */
  readonly split: readonly (Span & { readonly name: string })[];
  /** Whether the split is a range because the Part B deductible was not entered. */
  readonly deductible: boolean;
  /** The lines it leaves out, because they have no amount, and why. */
  readonly without: readonly { readonly id: string; readonly why: NoAmount }[];
  /** The shares there are, known yet or not: where every line is not assigned, the federal cut is no share of its own. */
  readonly names: readonly string[];
  /** Why Medicare and the patient together pay more or less than Medicare allows; empty where the shares add up to it. */
  readonly differs: string;
  /** What `differs` can say of these lines, whatever the answers: its room is kept. */
  readonly mayDiffer: string;
}

/** Whether an estimate has an allowed amount, $0 included. */
function allows(estimate: Estimate): boolean {
  const { allowed } = estimate.amounts as Partial<Estimate['amounts']>;
  return cents(allowed?.value) !== null;
}

/**
 * Why a claim's amounts are not one total (ENG-09): a line that two systems pay has two amounts; and amounts of different
 * dates, or national and local ones, are never added. A line without an amount decides nothing. Empty where nothing is in
 * the way.
 */
export function whyNoTotal(lines: readonly Line[], totals: readonly Total[]): string {
  const twice = lines
    .filter((l) => new Set(l.estimates.filter(allows).map((e) => e.paymentSystem)).size > 1)
    .map((l) => l.id);
  if (twice.length > 0) {
    return `${lineNames(twice)} ${twice.length === 1 ? 'is' : 'are'} priced under more than one fee schedule, so there is no single total.`;
  }
  const counted = new Set(
    totals
      .filter((t) => t.amount === 'allowed')
      .flatMap((t) =>
        [t, ...t.subtotals].flatMap((x) => x.linesIncluded.map((id) => `${t.paymentSystem}|${id}`)),
      ),
  );
  const amounts = lines.flatMap((l) =>
    l.estimates.filter((e) => counted.has(`${e.paymentSystem}|${l.id}`)),
  );
  const places = new Set(amounts.map((e) => e.facts.geographicBasis));
  if (places.has('national') && places.has('local')) {
    return 'Some amounts are national and others are for your area, so they are not added together.';
  }
  const dates = amounts.map(({ facts: { dateBasis: d } }) =>
    d.kind === 'referenceDate' ? d.date : '',
  );
  return new Set(dates).size > 1
    ? 'The amounts use rates from different dates, so they are not added together.'
    : '';
}

/**
 * The claim's estimated total (WS-09): each line's allowed amount once, across payment systems. Null where there is no
 * one total.
 */
export function claimTotal(lines: readonly Line[], totals: readonly Total[]): ClaimTotal | null {
  if (whyNoTotal(lines, totals) !== '') {
    return null;
  }
  const parts = groups(lines, totals);
  const systems = [...new Set(parts.map((g) => g.system))];
  // One amount for each answer the claim leaves open; a system the answer does not matter to counts in each.
  const pick = (from: readonly Group[], of: (g: Group) => string | null, value: string | null) => {
    const own = from.filter((g) => of(g) === value);
    return own.length > 0 ? own : from;
  };
  const claims = answers(parts).map(([setting, status]) =>
    systems.map((system) =>
      answered(
        pick(
          pick(
            parts.filter((g) => g.system === system),
            (g) => g.setting,
            setting,
          ),
          (g) => g.qpStatus,
          status,
        )[0],
        setting,
        status,
      ),
    ),
  );
  const included = new Set<string>();
  const schedules = new Set<string>();
  const sums: bigint[] = [];
  const split = new Map<string, bigint[]>();
  // Who pays it with each answer, to tell whether an answer matters.
  const paidBy = new Set<string>();
  let whole = true;
  // On a line that is not assigned the patient bears the federal cut, so it is no share of its own.
  const billed = parts.some(unassigned);
  const cut = !billed || parts.some((g) => hasAmount(g) && !paysNothing(g) && assigned(g).size > 0);
  const names = cut ? shareNames : [shareNames[0], shareNames[2]];
  let differs = '';
  const [more, less] = [moreText(parts), lessText(parts)];
  for (const claim of claims) {
    let sum: bigint | null = null;
    for (const total of claim.flatMap((g) => g.totals.get('allowed') ?? [])) {
      const value = cents(shownValue(total).value);
      if (value === null) {
        if (total.subtotals.length > 1) {
          return null;
        }
        continue;
      }
      sum = (sum ?? 0n) + value;
      schedules.add(total.paymentSystem);
      for (const id of (partial(total) ? total.subtotals[0] : total).linesIncluded) {
        included.add(id);
      }
    }
    if (sum === null) {
      return null;
    }
    sums.push(sum);
    const drawn = claim.filter((g) => hasAmount(g) && !paysNothing(g)).map(sharesOf);
    paidBy.add(JSON.stringify(drawn));
    whole &&= drawn.every((b) => b.length > 0);
    if (whole && drawn.length === 0) {
      names.forEach((name) => split.set(name, [...(split.get(name) ?? []), 0n]));
    }
    if (whole) {
      for (const scenario of new Set(drawn.flatMap((b) => b.map((x) => x.scenario)))) {
        if (scenario === null && drawn.some((b) => b[0].scenario !== null)) {
          continue;
        }
        const segments = drawn.flatMap(
          (b) => (b.find((x) => x.scenario === scenario) ?? b[0]).segments,
        );
        const paid = sumOf({ segments });
        differs ||= paid > sum ? more : paid < sum ? less : '';
        for (const name of names.filter((n) => segments.some((x) => x.name === n))) {
          const amount = segments
            .filter((x) => x.name === name)
            .reduce((n, x) => n + (cents(x.value) ?? 0n), 0n);
          split.set(name, [...(split.get(name) ?? []), amount]);
        }
      }
    }
  }
  const shares = whole ? [...split].map(([name, values]) => ({ name, ...span(values) })) : [];
  return {
    allowed: span(sums),
    schedules: schedules.size,
    choice: new Set(sums).size > 1,
    narrows: paidBy.size > 1,
    // An earlier claim may leave none of it, whether it was met before or not.
    deductible:
      shares.some((s) => s.low !== s.high) && claims.flat().some((g) => sharesOf(g).length > 1),
    split: shares,
    names,
    differs: whole ? differs : '',
    mayDiffer: more || less,
    without: lines
      .filter((l) => !included.has(l.id))
      .map((l) => ({ id: l.id, why: whyNoAmount(l, l.estimates.at(0)) })),
  };
}

/** Whether an open answer decides who pays what of a line of a fee schedule, because of the deductible (ADJ-07). */
const hasAnswers = (group: Group): boolean =>
  group.entries.some((e) => (e.estimate.ifAnswered ?? []).length > 0);

/** The answers the fee schedules leave open: each setting with each clinician's status; null where there is nothing to ask. */
function answers(parts: readonly Group[]): [string | null, string | null][] {
  const values = (field: 'setting' | 'qpStatus') => {
    const found = parts.flatMap((g) => [
      g[field],
      ...g.entries.flatMap((e) => (e.estimate.ifAnswered ?? []).map((a) => a[field] ?? null)),
    ]);
    const known = [...new Set(found.filter((v) => v !== null))];
    return known.length > 0 ? known : [null];
  };
  const statuses = values('qpStatus');
  return values('setting').flatMap((setting) =>
    statuses.map((status): [string | null, string | null] => [setting, status]),
  );
}

/**
 * A fee schedule with an answer given: a line that an open answer leaves more or less of the deductible has that answer's
 * shares, from the engine, and the totals add them (ADJ-07). As it is where no line has any, or none for the answer.
 */
function answered(group: Group, setting: string | null, status: string | null): Group {
  if (!hasAnswers(group)) {
    return group;
  }
  const entries = group.entries.map((entry) => {
    const share = entry.estimate.ifAnswered?.find(
      (a) => (a.setting ?? setting) === setting && (a.qpStatus ?? status) === status,
    );
    return share
      ? {
          line: entry.line,
          cut: share.sequestration,
          estimate: {
            ...entry.estimate,
            amounts: {
              ...entry.estimate.amounts,
              medicarePayment: share.medicarePayment,
              patientResponsibility: share.patientResponsibility,
            },
          },
        }
      : entry;
  });
  const totals = new Map(group.totals);
  const allowed = group.totals.get('allowed');
  for (const kind of ['medicarePayment', 'patientResponsibility']) {
    const total = totals.get(kind);
    const own = entries
      .map((e) => ({
        id: e.line.id,
        amount: (e.estimate.amounts as Partial<Estimate['amounts']>)[kind],
      }))
      .filter((x) => x.amount && x.amount.status !== 'unavailable');
    const sub = total?.subtotals.at(0) ?? allowed?.subtotals.at(0);
    if (!total || total.subtotals.length > 1 || own.length === 0) {
      continue;
    }
    const sum = (scenario: string | null) =>
      format(own.reduce((n, x) => n + (cents(scenarioValue(x.amount, scenario)) ?? 0n), 0n));
    const base = own[0].amount ?? total.value;
    const value: Schemas['AmountBody'] = own.some((x) => x.amount?.status === 'scenarios')
      ? {
          ...base,
          status: 'scenarios',
          value: null,
          scenarios: ['met', 'notMet'].map((deductible) => ({
            deductible,
            value: sum(deductible),
          })),
        }
      : { ...base, status: 'available', value: sum(null), scenarios: null };
    const linesIncluded = own.map((x) => x.id);
    totals.set(
      kind,
      own.length === Number(total.linesTotal) || !sub
        ? { ...total, value, linesIncluded, excluded: [], subtotals: [] }
        : { ...total, linesIncluded, subtotals: [{ ...sub, value, linesIncluded }] },
    );
  }
  return { ...group, entries, totals };
}

/**
 * What Medicare or the patient pays of a fee schedule, or of one of its lines, from the least to the most, where only an
 * open answer about an earlier line keeps it from one amount (ADJ-07); null elsewhere.
 */
export function openSpan(of: Group | Estimate, kind: string): Span | null {
  const amounts =
    'entries' in of
      ? answers([of]).map(([setting, status]) => {
          const total = answered(of, setting, status).totals.get(kind);
          return total && hasAnswers(of) ? shownValue(total) : null;
        })
      : (of.ifAnswered ?? []).map((a) =>
          kind === 'medicarePayment'
            ? a.medicarePayment
            : kind === 'patientResponsibility'
              ? a.patientResponsibility
              : null,
        );
  const values = amounts.flatMap((a) =>
    a?.status === 'scenarios' ? (a.scenarios ?? []).map((s) => cents(s.value)) : [cents(a?.value)],
  );
  const known = values.filter((v) => v !== null);
  return known.length > 0 && known.length === values.length ? span(known) : null;
}

/** Whether a fee schedule has an allowed amount; one with none is in neither the claim's total nor who pays it. */
function hasAmount(group: Group): boolean {
  const allowed = group.totals.get('allowed');
  return !!allowed && cents(shownValue(allowed).value) !== null;
}

/** Whether every priced line of a fee schedule is denied: no one pays anything of it, so it adds nothing to who pays what. */
function paysNothing(group: Group): boolean {
  return (
    sameLines(group) !== null &&
    totalKinds.every((kind) => {
      const total = group.totals.get(kind);
      const value = total && shownValue(total);
      return value?.status === 'available' && cents(value.value) === 0n;
    })
  );
}

/**
 * The lines the allowed, Medicare and patient amounts shown all cover; null where they are not for the same lines. A line
 * Medicare pays nothing for on its own, such as one packaged into another, has no allowed amount and adds $0 to what
 * Medicare or the patient pays.
 */
function sameLines(group: Group): ReadonlySet<string> | null {
  const [allowed, medicare, patient] = totalKinds.map((kind) => {
    const total = group.totals.get(kind);
    const of = total && (partial(total) ? total.subtotals[0] : total);
    const whole =
      total && (partial(total) || of?.linesIncluded.length === Number(total.linesTotal));
    return new Set(whole ? of?.linesIncluded : []);
  });
  const addsNothing = (id: string, kind: 'medicarePayment' | 'patientResponsibility') =>
    group.entries
      .filter((e) => e.line.id === id)
      .every(({ estimate }) => {
        const amount = (estimate.amounts as Partial<Estimate['amounts']>)[kind];
        const values = amount?.status === 'scenarios' ? (amount.scenarios ?? []) : [amount];
        return values.length > 0 && values.every((x) => cents(x?.value) === 0n);
      });
  return allowed.size > 0 &&
    [...allowed].every((id) => medicare.has(id) && patient.has(id)) &&
    [...medicare].every((id) => allowed.has(id) || addsNothing(id, 'medicarePayment')) &&
    [...patient].every((id) => allowed.has(id) || addsNothing(id, 'patientResponsibility'))
    ? allowed
    : null;
}

const limitingCharge = 'limiting_charge';

/** Whether a line's estimate is priced as not assigned, so its patient can owe more than Medicare allows. */
function billedInFull(estimate: Estimate): boolean {
  return estimate.facts.defaults.some((d) => d.reason === limitingCharge);
}

/** Whether a fee schedule has a line of a claim that is not assigned. */
export function unassigned(group: Group): boolean {
  return group.entries.some((e) => billedInFull(e.estimate));
}

/** The lines of a fee schedule that are priced as assigned, as some are on a claim that is not. */
function assigned(group: Group): ReadonlySet<string> {
  return new Set(group.entries.filter((e) => !billedInFull(e.estimate)).map((e) => e.line.id));
}

/**
 * Whether a fee schedule has clinicians a critical access hospital bills for, whom Medicare pays more than its usual share
 * (PS-01), except for telehealth (GT).
 */
function raised(group: Group): boolean {
  return group.entries.some(
    ({ line: { input } }) =>
      input.setting === 'criticalAccessHospital' && !(input.modifiers ?? []).includes('GT'),
  );
}

/** Medicare's payment for a therapy assistant's service, a part of its usual share (ADJ-05). */
const isAssistant = (rule: string) => rule === 'physician-fee-schedule.therapy-assistant';

/** The clinician's own percentage, up or down, on what Medicare pays (ADJ-05). */
const isQuality = (rule: string) => rule.endsWith('.mips');

const stepOf = (estimate: Estimate, is: (rule: string) => boolean) =>
  (estimate.trace ?? []).find((s) => is(s.rule));

const hasStep = (group: Group, is: (rule: string) => boolean) =>
  group.entries.some((e) => stepOf(e.estimate, is) !== undefined);

interface Share {
  readonly scenario: string | null;
  readonly segments: readonly { readonly name: string; readonly value: string }[];
}

/**
 * Who pays what of a fee schedule, for each deductible case: its bars, or, where Medicare or the patient pays another share
 * than usual, what each pays, which can come to more or less than Medicare allows, with the federal cut of any line that is
 * assigned. Empty where they are not known.
 */
function sharesOf(group: Group): readonly Share[] {
  const drawn = bars(group);
  const [medicare, patient] = [
    group.totals.get('medicarePayment'),
    group.totals.get('patientResponsibility'),
  ];
  const lines = sameLines(group);
  if (
    drawn.length > 0 ||
    (moreText([group]) === '' && lessText([group]) === '') ||
    !lines ||
    !medicare ||
    !patient
  ) {
    return drawn;
  }
  const [paid, owed] = [shownValue(medicare), shownValue(patient)];
  const cases = [paid, owed].find((a) => a.status === 'scenarios')?.scenarios;
  const others = new Set([...assigned(group)].filter((id) => lines.has(id)));
  const found = (cases?.map((s) => s.deductible) ?? [null]).map((scenario) => {
    const [m, p] = [cents(scenarioValue(paid, scenario)), cents(scenarioValue(owed, scenario))];
    const cut = reduction(group, others, scenario);
    return m === null || p === null || cut === null
      ? null
      : {
          scenario,
          segments: [
            { name: shareNames[0], value: format(m) },
            ...(others.size > 0 ? [{ name: shareNames[1], value: format(cut) }] : []),
            { name: shareNames[2], value: format(p) },
          ],
        };
  });
  const known = found.filter((x) => x !== null);
  return known.length === found.length ? known : [];
}

const sumOf = ({ segments }: Pick<Share, 'segments'>) =>
  segments.reduce((n, x) => n + (cents(x.value) ?? 0n), 0n);

function span(values: readonly bigint[]): Span {
  const [low, high] = [
    values.reduce((a, b) => (b < a ? b : a)),
    values.reduce((a, b) => (b > a ? b : a)),
  ];
  return { low: format(low), high: format(high) };
}

/** Why who pays what comes to more than the total on a claim that is not assigned (ADJ-02). */
const unassignedText =
  'The claim is not assigned, so the patient can owe more than Medicare allows.';

/** The same for a critical access hospital's clinicians (PS-01). */
const raisedText =
  'Medicare pays this hospital 15 percent more for clinicians, so these add up to more than it allows.';

/** The same for a line Medicare does not cover, by its modifier. */
const owedText =
  'Medicare does not cover one or more lines, and the patient owes their charge, so these add up to more than it allows.';

/** Why it comes to less than the total: a therapy assistant's service (ADJ-05). */
const assistedText =
  'Medicare pays only part of its usual share for a therapy assistant’s service, so these add up to less than it allows.';

/** Why it comes to more or less: the clinician's own percentage (ADJ-05). */
const qualityText =
  'The quality payment adjustment entered (MIPS) changes what Medicare pays, so these do not add up to what it allows.';

/** Whether the patient owes the charge of a line of the group that Medicare does not cover. */
function owesCharge(group: Group): boolean {
  return group.entries.some(
    ({ estimate }) =>
      estimate.facts.defaults.some((d) => d.reason === 'modifier_denied') &&
      (cents(estimate.amounts['patientResponsibility'].value) ?? 0n) > 0n,
  );
}

/** Why who pays what of these fee schedules can come to more than Medicare allows; empty where it cannot. */
function moreText(parts: readonly Group[]): string {
  return parts.some(unassigned)
    ? unassignedText
    : parts.some(raised)
      ? raisedText
      : parts.some(owesCharge)
        ? owedText
        : parts.some((g) => hasStep(g, isQuality))
          ? qualityText
          : '';
}

/** The same, for less than it allows. */
function lessText(parts: readonly Group[]): string {
  return parts.some((g) => hasStep(g, isAssistant))
    ? assistedText
    : parts.some((g) => hasStep(g, isQuality))
      ? qualityText
      : '';
}

/** What the claim's total is, in the panel and with the estimate alike. */
export function totalMeans(total: ClaimTotal): string {
  return `What Medicare allows for this claim${total.schedules > 1 ? `, from ${String(total.schedules)} fee schedules` : ''}`;
}

/** One claim of an estimate: the only one, or one payee's where a facility, a clinician or a supplier is each paid. */
export interface Claim {
  readonly key: string;
  /** "Hospital’s claim"; empty where there is only one claim. */
  readonly name: string;
  /** "the hospital"; empty where there is only one claim. */
  readonly biller: string;
  /** "Priced from the ambulance fee schedule.", on a supplier's claim; empty on any other. */
  readonly from: string;
  /** The lines it has a payment for. */
  readonly lines: readonly string[];
  readonly groups: readonly Group[];
  readonly total: ClaimTotal | null;
  /** Why it has amounts but no total; empty otherwise. */
  readonly why: string;
}

const payees = ['facility', 'clinician', 'supplier', null];

/**
 * The claims the lines are paid on (PS-04): one, or, at a facility with a claim of its own, one for each payee, the
 * facility's first. A line paid to two of them is on both, with each one's amount; their totals are never added. Equipment,
 * laboratory tests and ambulance trips each have a supplier of their own, so a claim of their own.
 */
export function claims(lines: readonly Line[], totals: readonly Total[]): Claim[] {
  const parts = groups(lines, totals);
  const asc = lines.some((l) => l.input.setting === 'asc');
  const billerIn = (of: { paymentSystem: string; payee?: string | null }) => billerOf(of, asc);
  const inGroup = (g: Group) => billerIn({ paymentSystem: g.system, payee: g.payee });
  const billers = payees.flatMap((p) => [
    ...new Set(parts.filter((g) => g.payee === p).map((g) => inGroup(g))),
  ]);
  if (billers.length < 2) {
    return [
      {
        key: '',
        name: '',
        biller: '',
        from: '',
        lines: lines.map((l) => l.id),
        groups: parts,
        total: claimTotal(lines, totals),
        why: whyNoTotal(lines, totals),
      },
    ];
  }
  return billers.map((biller) => {
    const own = lines
      .map((l) => ({ ...l, estimates: l.estimates.filter((e) => billerIn(e) === biller) }))
      .filter((l) => l.estimates.length > 0);
    const ownTotals = totals.filter((t) => billerIn(t) === biller);
    const ownGroups = parts.filter((g) => inGroup(g) === biller);
    return {
      key: biller.replace(' ', '-') || 'other',
      name: biller === '' ? 'Other services' : `${capital(biller)}’s claim`,
      biller: biller === '' ? 'another provider' : `the ${biller}`,
      from: ownGroups[0].payee === 'supplier' ? suppliedFrom(ownGroups) : '',
      lines: own.map((l) => l.id),
      groups: ownGroups,
      total: claimTotal(own, ownTotals),
      why: whyNoTotal(own, ownTotals),
    };
  });
}

/** One line of a claim, as a remittance lists it: what it is priced from and what Medicare allows for it. */
export interface ClaimLine {
  readonly key: string;
  readonly line: string;
  readonly code: string;
  readonly modifiers: readonly string[];
  /** Which part of a test it is, where a facility and a clinician each bill one; empty otherwise. */
  readonly part: string;
  /** The payment system, and the first of its groups the line is in; empty for a line with no estimate. */
  readonly system: string;
  readonly group: string;
  /** Null for a line with no amount. */
  readonly allowed: Span | null;
  /** Why it has none; null for a line with an amount. */
  readonly why: NoAmount | null;
}

/** A claim's lines in the order entered, a line that two payment systems pay once for each; they add up to its total. */
export function claimLines(claim: Claim, lines: readonly Line[]): ClaimLine[] {
  return lines
    .filter((l) => claim.lines.includes(l.id))
    .flatMap((line) => {
      const of = {
        line: line.id,
        code: line.input.code ?? '',
        modifiers: line.input.modifiers ?? [],
      };
      const found = new Map<string, { group: string; estimate: Estimate; values: bigint[] }>();
      for (const group of claim.groups) {
        for (const { estimate } of group.entries.filter((e) => e.line.id === line.id)) {
          const row = found.get(group.system) ?? { group: group.key, estimate, values: [] };
          const { allowed } = estimate.amounts as Partial<Estimate['amounts']>;
          const value = cents(allowed?.value);
          found.set(group.system, {
            ...row,
            values: value === null ? row.values : [...row.values, value],
          });
        }
      }
      return found.size === 0
        ? [
            {
              ...of,
              key: line.id,
              part: '',
              system: '',
              group: '',
              allowed: null,
              why: whyNoAmount(line),
            },
          ]
        : [...found].map(([system, row]) => ({
            ...of,
            key: `${line.id}|${system}`,
            part: partName(row.estimate),
            system,
            group: row.group,
            allowed: row.values.length > 0 ? span(row.values) : null,
            why: row.values.length > 0 ? null : whyNoAmount(line, row.estimate),
          }));
    });
}

// A test that a facility and a clinician each bill a part of: the test itself, and reading its results.
function partName(estimate: Estimate): string {
  const has = (reason: string) => estimate.facts.defaults.some((d) => d.reason === reason);
  return has(testOnly) ? 'The test itself' : has(readingOnly) ? 'Reading the results' : '';
}

/** What a supplier's claim is priced from, as its card says it. */
const supplierLists: Readonly<Record<string, string>> = {
  ambulance: 'the ambulance fee schedule',
  'clinical-lab': 'the clinical laboratory fee schedule',
  dmepos: 'the DMEPOS fee schedule',
  'part-b-drugs': 'the Part B drug prices',
  'vaccine-administration': 'the vaccine administration rates',
};

function suppliedFrom(of: readonly Group[]): string {
  const lists = [...new Set(of.map((g) => supplierLists[g.system] ?? systemName(g.system)))];
  return `Priced from ${listing(lists)}.`;
}

/** Why the panel has several totals and no sum of them; the estimate says more. */
export const paidSeparately = 'Medicare pays each one separately, so they are not added together.';

/** Who bills what, for someone new to it: under the totals of several claims (PS-04). */
export function claimsText(of: readonly Claim[]): string {
  const who = of.map((c) => c.biller);
  const shared = of.some((c) =>
    c.lines.some((id) => of.some((o) => o !== c && o.lines.includes(id))),
  );
  return `${capital(listing(who))} each bill Medicare for their own part and are paid separately, so these totals are not added together.${
    !shared
      ? ''
      : of.length === 2
        ? ' A line that is paid to both is on both claims.'
        : ' A line that is paid to more than one of them is on each of their claims.'
  }`;
}

const priceLists: Readonly<Record<string, string>> = {
  ambulance: 'the ambulance fee schedule',
  'clinical-lab': 'the laboratory fee schedule',
  dmepos: 'the DMEPOS fee schedule',
  'part-b-drugs': 'the Part B drug prices',
  'physician-fee-schedule': 'the physician fee schedule',
  'vaccine-administration': 'the vaccine administration rates',
};

/**
 * Why a hospital's amount comes from a price list that is not its own, such as therapy from the physician fee schedule
 * (OPPS status indicator A); empty for any other group (PS-04).
 */
export function hospitalPaidText(group: Group): string {
  const list = priceLists[group.system];
  if (group.payee !== 'facility' || !list) {
    return '';
  }
  const several = linesWith(group).length > 1;
  const alone =
    group.system === 'physician-fee-schedule' && linesWith(group, testOnly).length === 0;
  return `Medicare uses ${list} to price ${several ? 'these services' : 'this service'} for hospitals too. The hospital bills ${several ? 'them' : 'it'} and is paid this amount${alone ? '; the clinician is not' : ''}.`;
}

// A test that a facility and a clinician each bill a part of: the test itself, and reading its results.
const testOnly = 'technical_component_only';
const readingOnly = 'professional_component_only';

/** The group's lines, or those whose estimate has a label. */
function linesWith(group: Group, reason?: string): string[] {
  return [
    ...new Set(
      group.entries
        .filter((e) => !reason || e.estimate.facts.defaults.some((d) => d.reason === reason))
        .map((e) => e.line.id),
    ),
  ];
}

function capital(text: string): string {
  return text.charAt(0).toUpperCase() + text.slice(1);
}

/** "$72.33", or "$72.33 to $105.13". */
export function spanText(span: Span): string {
  return span.low === span.high
    ? dollars(span.low)
    : `${dollars(span.low)} to ${dollars(span.high)}`;
}

/** The same in the parts a line may break between: an amount never breaks, a range only before "to". */
export function spanParts(span: Span): string[] {
  return spanText(span).split(/ (?=to )/);
}

/** The plain name of a setting the physician fee schedule pays differently for (WS-03, PS-04). */
export function settingName(setting: string): string {
  return setting === 'facility'
    ? 'Facility rate'
    : setting === 'nonFacility'
      ? 'Non-facility rate'
      : setting;
}

/** Which of a line's rates one is, in a few words: "Office rate, other clinician"; empty where there is only one. */
export function rateName(
  setting: string | null | undefined,
  qpStatus: string | null | undefined,
): string {
  return [
    setting ? (setting === 'nonFacility' ? 'Office rate' : settingName(setting)) : '',
    qpStatus ? (qpStatus === 'qp' ? 'qualifying APM participant' : 'other clinician') : '',
  ]
    .filter((t) => t !== '')
    .join(', ');
}

/** The plain name of a qualifying Alternative Payment Model (APM) participant status (ADJ-10). */
export function qpStatusName(status: string): string {
  return status === 'qp'
    ? 'Qualifying Alternative Payment Model participant'
    : 'Not a qualifying Alternative Payment Model participant';
}

/**
 * The facts beside a group's amounts: date of service and date basis, geographic basis, defaults, and the deductible
 * scenario choice, which is shown above the amounts it splits in two (RES-06, ADJ-07).
 */
export interface Facts {
  readonly dates: readonly string[];
  readonly dateBases: readonly string[];
  readonly geography: readonly string[];
  readonly defaults: readonly Assumed[];
  readonly deductible: Schemas['ReasonBody'] | null;
}

/** Something assumed, with the lines it is about; none where it is about every line of the fee schedule. */
export type Assumed = Schemas['ReasonBody'] & { readonly lines: readonly string[] };

const unknownDeductible = 'default_deductible';

/** What the engine records where neither the deductible nor coinsurance applies (ADJ-06), on a claim assigned or not. */
const free: ReadonlySet<string> = new Set(['no_cost_sharing', 'no_cost_sharing_unassigned']);

/** The sentence that says neither the deductible nor coinsurance applies to an estimate; empty where one does. */
export function freeText(estimate: Estimate): string {
  return estimate.facts.defaults.find((d) => free.has(d.reason))?.text ?? '';
}

/** The same for a fee schedule whose every line it holds for, said once for all of them; empty where it does not. */
export function freeGroup(group: Group): string {
  const texts = new Set(group.entries.map((e) => freeText(e.estimate)));
  return texts.size === 1 ? [...texts][0] : '';
}

/**
 * Whether the deductible can change nothing on a fee schedule: none of its lines takes it, or Medicare allows nothing for
 * those that would, such as one a coding edit denies.
 */
export function noDeductible(group: Group): boolean {
  const nothing = (estimate: Estimate) =>
    allows(estimate) && cents(estimate.amounts['allowed'].value ?? '') === 0n;
  const free = group.entries.filter(({ estimate }) => freeText(estimate) !== '');
  return free.length > 0 && group.entries.every((e) => free.includes(e) || nothing(e.estimate));
}

/**
 * What place the amounts are for. Lines that differ are named: one sentence for each kind says nothing about which line it
 * is for.
 */
function geographyOf(group: Group): string[] {
  const places = new Map<string, Set<string>>();
  for (const { line, estimate } of group.entries) {
    const place = placeOf(estimate);
    places.set(place, (places.get(place) ?? new Set()).add(line.id));
  }
  return places.size < 2
    ? [...places.keys()]
    : [...places].map(([place, ids]) => `${lineNames([...ids])}: ${uncapital(place)}`);
}

const uncapital = (text: string) => text.charAt(0).toLowerCase() + text.slice(1);

export function facts(group: Group): Facts {
  const unique = <T>(items: T[]) => [...new Set(items)];
  const defaults = new Map<string, Assumed>();
  for (const { line, estimate } of group.entries) {
    for (const d of estimate.facts.defaults) {
      const had = defaults.get(d.text);
      defaults.set(d.text, { ...d, lines: [...new Set([...(had?.lines ?? []), line.id])] });
    }
  }
  const all = new Set(group.entries.map((e) => e.line.id)).size;
  const dateBases = unique(group.entries.map((e) => e.estimate.facts.dateBasis.text));
  // What Medicare denies is no assumption: it is said once, under Attention.
  const said = new Set(attention(group).map((item) => item.text));
  return {
    dates: unique(group.entries.map((e) => e.estimate.facts.dateOfService)).sort(),
    dateBases,
    geography: geographyOf(group),
    defaults: [...defaults.values()]
      .filter(
        (d) =>
          d.reason !== unknownDeductible &&
          !free.has(d.reason) &&
          !dateBases.includes(d.text) &&
          !(denials.has(d.reason) && said.has(d.text)),
      )
      .map((d) => (d.lines.length === all ? { ...d, lines: [] } : d)),
    deductible: [...defaults.values()].find((d) => d.reason === unknownDeductible) ?? null,
  };
}

/** Why Medicare denies a line: a modifier that says it does not cover it, or a coding edit (ENG-10). */
export const denials: ReadonlySet<string> = new Set([
  'add_on_primary_denied',
  'modifier_denied',
  'mue_day_denied',
  'mue_day_denied_with_claims',
  'mue_days_denied',
  'mue_line_denied',
  'ptp_denied',
  'ptp_denied_same_modifier',
  'ptp_denied_without_modifier',
  'visit_complexity_add_on_not_paid',
]);

/** Why Medicare denies all of an estimate, by a modifier or its coding edits; null where it does not. */
export function denialOf(estimate: Schemas['EstimateBody']): string | null {
  const { allowed } = estimate.amounts as Partial<Schemas['EstimateBody']['amounts']>;
  return allowed?.status === 'available' && Number(allowed.value) === 0
    ? (estimate.facts.defaults.find((d) => denials.has(d.reason))?.text ?? null)
    : null;
}

/** An attention item, with the lines it applies to (RES-06). */
export interface Attention {
  readonly reason: string;
  readonly text: string;
  readonly affects: readonly string[];
  readonly lines: readonly string[];
  readonly nextSteps: readonly Schemas['NextStepBody'][];
  /** The rule IDs of the checks it is about, named before its text. */
  readonly checks: readonly string[];
}

/** The group's attention items, each listed once with every line it applies to. */
export function attention(group: Group): Attention[] {
  const items = new Map<string, Attention>();
  const add = (line: string, item: Schemas['AttentionBody']) => {
    const k = `${item.reason}|${item.text}`;
    const had = items.get(k);
    items.set(k, {
      reason: item.reason,
      text: item.text,
      affects: [...new Set([...(had?.affects ?? []), ...item.affects])],
      lines: had?.lines.includes(line) ? had.lines : [...(had?.lines ?? []), line],
      nextSteps: had?.nextSteps ?? item.nextSteps,
      checks: [...new Set([...(had?.checks ?? []), ...(item.checks ?? [])])],
    });
  };
  for (const { line, estimate } of group.entries) {
    for (const item of [...line.attention, ...estimate.attention]) {
      add(line.id, item);
    }
  }
  return [...items.values()];
}

/** A line of a group with no amount: why, once, and what to do about it. */
export interface Lacking {
  readonly line: string;
  readonly why: NoAmount;
  readonly texts: readonly string[];
  readonly nextSteps: readonly Schemas['NextStepBody'][];
}

/**
 * The lines of a group that has nothing to total: no line has an allowed amount, so its amounts would each give the same
 * reason. Empty where any has one, or where Medicare pays something.
 */
export function lacking(group: Group): Lacking[] {
  const priced = group.entries.some(({ estimate }) => {
    const { allowed } = estimate.amounts as Partial<Estimate['amounts']>;
    return allowed?.status !== 'unavailable';
  });
  if (priced) {
    return [];
  }
  return group.entries.map(({ line, estimate }) => {
    const amounts = estimate.amounts as Partial<Estimate['amounts']>;
    const [first, ...rest] = (
      ['feeSchedule', 'allowed', 'medicarePayment', 'patientResponsibility'] as const
    ).flatMap((kind) => amounts[kind]?.reason ?? []);
    const nothing = cents(amounts['medicarePayment']?.value) === 0n;
    return {
      line: line.id,
      why: whyNoAmount(line, estimate),
      texts: [
        ...new Set([
          first.text,
          ...(nothing ? ['Medicare pays $0.00.', ...rest.map((r) => r.text)] : []),
        ]),
      ],
      nextSteps:
        [...line.attention, ...estimate.attention].find((a) => a.reason === first.reason)
          ?.nextSteps ?? [],
    };
  });
}

/** An attention item's sentence after the names of the checks it is about, unless the sentence says them itself. */
export function attentionText(
  item: Schemas['AttentionBody'],
  ruleName: (rule: string) => string,
): string {
  const names = (item.checks ?? [])
    .map(ruleName)
    .filter((name) => !item.text.toLowerCase().includes(name.toLowerCase()));
  return [names.join(' and '), item.text].filter((part) => part !== '').join(': ');
}

/** "Affects the allowed amount and estimated Medicare payment."; nothing when it affects them all, which goes without saying. */
export function affectsText(affects: readonly string[]): string {
  if (totalKinds.every((k) => affects.includes(k))) {
    return '';
  }
  const names = amountKinds
    .filter((k) => affects.includes(k))
    .map((k) => amountName(k).charAt(0).toLowerCase() + amountName(k).slice(1));
  return names.length === 0 ? '' : `Affects the ${listing(names)}.`;
}

/** The value an amount shows in one deductible scenario, or its single value. */
export function scenarioValue(
  amount: Schemas['AmountBody'] | undefined,
  deductible: string | null,
): string | null {
  if (!amount) {
    return null;
  }
  if (amount.status === 'scenarios') {
    return amount.scenarios?.find((s) => s.deductible === deductible)?.value ?? null;
  }
  return amount.status === 'available' ? (amount.value ?? null) : null;
}

/** One segment of the breakdown bar (DSN-08). */
export interface Segment {
  readonly kind: 'medicare' | 'reduction' | 'patient';
  readonly name: string;
  readonly value: string;
  readonly share: number;
}

export interface Bar {
  readonly scenario: string | null;
  /** "If the deductible is met"; empty for the only bar. */
  readonly name: string;
  readonly segments: readonly Segment[];
}

/** Who gets what of an allowed amount, in the order shown. */
export const shareNames = ['Medicare pays', 'Federal cut', 'Patient pays'] as const;

const sequestration = 'common.sequestration';

/**
 * The Medicare and patient breakdown, one bar per deductible scenario, only where the Medicare payment, its
 * reduction (sequestration, from the trace) and the patient responsibility add up to the displayed allowed amount
 * for the same lines, all of them or those that could be priced (DSN-08). Otherwise no bar: the labeled amounts and the
 * math stay.
 */
export function bars(group: Group): Bar[] {
  const allowed = group.totals.get('allowed');
  const medicare = group.totals.get('medicarePayment');
  const patient = group.totals.get('patientResponsibility');
  const lines = sameLines(group);
  if (!allowed || !medicare || !patient || !lines) {
    return [];
  }
  const [medicareValue, patientValue] = [shownValue(medicare), shownValue(patient)];
  const allowedCents = cents(shownValue(allowed).value);
  if (allowedCents === null || allowedCents <= 0n) {
    return [];
  }
  const scenarios: (string | null)[] =
    medicareValue.status === 'scenarios'
      ? (medicareValue.scenarios ?? []).map((s) => s.deductible)
      : [null];
  const result: Bar[] = [];
  for (const scenario of scenarios) {
    const paid = cents(scenarioValue(medicareValue, scenario));
    const owed = cents(scenarioValue(patientValue, scenario));
    const reduced = reduction(group, lines, scenario);
    if (
      paid === null ||
      owed === null ||
      reduced === null ||
      paid + reduced + owed !== allowedCents
    ) {
      return [];
    }
    const segment = (kind: Segment['kind'], name: string, amount: bigint): Segment => ({
      kind,
      name,
      value: format(amount),
      share: Number((amount * 10000n) / allowedCents) / 100,
    });
    result.push({
      scenario,
      name: scenario === null ? '' : scenarioName(scenario),
      segments: [
        segment('medicare', shareNames[0], paid),
        segment('reduction', shareNames[1], reduced),
        segment('patient', shareNames[2], owed),
      ],
    });
  }
  return result;
}

/** Why the payments come to more than the allowed amount: a critical access hospital's addition (PS-01); empty elsewhere. */
export function addition(group: Group): string {
  const total = group.totals.get('allowed');
  const allowed = total ? cents(shownValue(total).value) : null;
  // A denied line comes to nothing, and equipment to what is allowed: neither has the addition.
  const more = allowed !== null && sharesOf(group).some((s) => sumOf(s) > allowed);
  return raised(group) && more
    ? 'Medicare pays a critical access hospital 15 percent more than its usual share for clinicians. So its payment and the patient’s add up to more than the allowed amount. The patient’s share does not change.'
    : '';
}

/** Why the payments do not add up to the allowed amount where Medicare's part is changed (ADJ-05); empty elsewhere. */
export function adjusted(group: Group): string {
  const total = group.totals.get('allowed');
  const allowed = total ? cents(shownValue(total).value) : null;
  if (allowed === null || sharesOf(group).every((s) => sumOf(s) === allowed)) {
    return '';
  }
  const assistants = group.entries.flatMap(({ line, estimate }) => {
    const share = stepOf(estimate, isAssistant)?.inputs.at(-1)?.value;
    return share === undefined ? [] : [{ id: line.id, share }];
  });
  const texts = [];
  if (assistants.length > 0) {
    const ids = [...new Set(assistants.map((x) => x.id))];
    const percent = String(Math.round(Number(assistants[0].share) * 10000) / 100);
    texts.push(
      `${group.entries.length > 1 ? `${lineNames(ids)}: a` : 'A'} therapy assistant furnished this service, so Medicare pays ${percent} percent of its usual share, and the provider receives that much less.`,
    );
  }
  if (group.entries.some((e) => stepOf(e.estimate, isQuality))) {
    texts.push('The quality payment adjustment entered (MIPS) changes what Medicare pays.');
  }
  return texts.length > 0 ? `${texts.join(' ')} The patient’s share does not change.` : '';
}

/** The labels every total of the group carries: shown once, not on each total (RES-06). */
export function sharedLabels(group: Group): Schemas['ReasonBody'][] {
  const all = totalKinds.flatMap((k) => group.totals.get(k) ?? []);
  return (all[0] ? labelsOf(all[0]) : []).filter((l) =>
    all.every((t) => labelsOf(t).some((o) => o.reason === l.reason)),
  );
}

/** Whether any line of a set has an amount Medicare allows. */
export function anyAllowed(set: { lines: readonly Schemas['LineBodyResult'][] }): boolean {
  return set.lines.some((l) => l.estimates.some(allows));
}

/**
 * "For priced lines only. Not included: lines 2 and 3." where a line has no estimate: the engine names every line left
 * out, in any year, so the estimate set says it once, with the way to each line's reason (ENG-09). Where no line has an
 * amount, none is priced, and each line's own reason says it all.
 */
export function pricedOnly(set: {
  lines: readonly Schemas['LineBodyResult'][];
  labels: readonly Schemas['ReasonBody'][];
}): string[] {
  return anyAllowed(set) && set.lines.some((l) => l.estimates.length === 0)
    ? [...new Set(set.labels.filter((l) => l.reason === 'priced_lines_only').map((l) => l.text))]
    : [];
}

/**
 * Whether a total stands for one subtotal: a line could not be priced, so the others' sum is shown in its place,
 * marked Subtotal (ENG-09).
 */
export function partial(total: Total): boolean {
  return total.value.status === 'unavailable' && total.subtotals.length === 1;
}

/** The amount a total shows: its own, or its one subtotal's. */
export function shownValue(total: Total): Schemas['AmountBody'] {
  return partial(total) ? total.subtotals[0].value : total.value;
}

/** A total's labels, or its one subtotal's, such as "Includes supplied rates" (ENG-13). */
export function labelsOf(total: Total): readonly Schemas['ReasonBody'][] {
  return partial(total) ? total.subtotals[0].labels : total.labels;
}

/** The labels of the totals named that the group does not already show once. */
export function ownLabels(group: Group, kinds: readonly string[]): Schemas['ReasonBody'][] {
  const shown = new Set(sharedLabels(group).map((l) => l.reason));
  const own = new Map<string, Schemas['ReasonBody']>();
  for (const kind of kinds) {
    const total = group.totals.get(kind);
    for (const l of total ? labelsOf(total) : []) {
      if (!shown.has(l.reason)) {
        own.set(l.reason, l);
      }
    }
  }
  return [...own.values()];
}

/** Whether any bar has a reduction to explain. */
export function reduces(drawn: readonly Bar[]): boolean {
  return drawn.some((b) => b.segments.some((s) => s.kind === 'reduction' && s.value !== '0.00'));
}

// The sequestration reduction across the group's lines in one scenario; null without the trace.
function reduction(
  group: Group,
  lines: ReadonlySet<string>,
  scenario: string | null,
): bigint | null {
  let sum = 0n;
  for (const { line, estimate, cut } of group.entries) {
    if (!lines.has(line.id)) {
      continue;
    }
    if (cut) {
      const value = cents(scenarioValue(cut, scenario));
      if (value === null) {
        return null;
      }
      sum += value;
      continue;
    }
    if (!estimate.trace) {
      return null;
    }
    for (const step of estimate.trace) {
      // A line the deductible does not touch has one reduction, which counts in both cases.
      if (
        step.rule === sequestration &&
        step.operation === 'multiply' &&
        (step.case == null || step.case === scenario)
      ) {
        const value = cents(step.result.value);
        if (value === null) {
          return null;
        }
        sum += value;
      }
    }
  }
  return sum;
}

/** Amounts added up, to the cent. */
export function summed(values: readonly (string | null)[]): string {
  return format(values.reduce((all, value) => all + (cents(value) ?? 0n), 0n));
}

function format(amount: bigint): string {
  const negative = amount < 0n;
  const abs = negative ? -amount : amount;
  return `${negative ? '-' : ''}${String(abs / 100n)}.${String(abs % 100n).padStart(2, '0')}`;
}

/** How a step's result was rounded, other than to cents: "one decimal", "4 decimals"; null when it was not. */
export function roundedTo(step: Schemas['StepBody']): string | null {
  const places = step.roundedToPlaces ?? (step.roundedToTenths ? 1 : null);
  return places == null ? null : places === 1 ? 'one decimal' : `${String(places)} decimals`;
}

/** The word before the numbers, for an operation written as a phrase. */
export function phrase(operation: string): string | null {
  return operation === 'lesserOf' ? 'lesser of' : operation === 'greaterOf' ? 'greater of' : null;
}

/** What goes between two numbers, as the engine writes the formula with names (EXP-01). */
export function between(operation: string): string {
  return (
    ({ add: '+', subtract: '−', multiply: '×', divide: '÷' } as Record<string, string>)[
      operation
    ] ?? 'and'
  );
}

/** Whether a step's line of numbers ends in "= result": one that only takes an amount over is that amount. */
export function hasOutcome(step: Schemas['StepBody']): boolean {
  return step.operation !== 'take' || step.roundedToCents || roundedTo(step) !== null;
}

/** A step's line of numbers as text, word for word what the math shows. */
export function numbers(step: Schemas['StepBody']): string {
  const word = phrase(step.operation);
  const rounded = roundedTo(step);
  return (
    (word ? `${word} ` : '') +
    step.inputs.map((value) => shown(value)).join(` ${between(step.operation)} `) +
    (hasOutcome(step) ? ` = ${shown(step.result)}` : '') +
    (step.roundedToCents ? ', rounded to cents' : '') +
    (rounded ? `, rounded to ${rounded}` : '')
  );
}

/** A value's text in the math: dollars, a percent or a number, as the trace formats it. */
export function shown(value: Schemas['ValueBody'] | Schemas['FactBody']): string {
  const format = 'format' in value ? value.format : 'text';
  if (format === 'dollars') {
    return dollars(value.value);
  }
  return format === 'percent' ? `${percent(value.value)}%` : value.value;
}

/** A fraction as a percent, exactly, by moving the decimal point: "0.2" is "20", "0.0125" is "1.25". */
export function percent(fraction: string): string {
  const negative = fraction.startsWith('-');
  const [whole = '', part = ''] = fraction.replace(/^[-+]/, '').split('.');
  const digits = whole + part.padEnd(2, '0');
  const point = whole.length + 2;
  const integer = digits.slice(0, point).replace(/^0+(?=\d)/, '');
  const decimals = digits.slice(point).replace(/0+$/, '');
  return `${negative ? '-' : ''}${integer}${decimals ? `.${decimals}` : ''}`;
}

/** The rate's source, as its badge says it (EXP-09). */
export function rateText(rate: Schemas['RateSourceBody'] | null | undefined): string | null {
  if (!rate) {
    return null;
  }
  switch (rate.kind) {
    case 'cmsDataset':
      return releaseText(rate.title, rate.dataset, rate.release, rate.effective);
    case 'contractorDataset':
      return `Medicare contractor's fees: ${releaseText(rate.title, rate.dataset, rate.release, rate.effective)}`;
    case 'user':
      return 'Your supplied rate';
    default:
      return rate.verified ? 'Web lookup, verified' : 'Web lookup, unverified';
  }
}

/** A plain-text copy of one estimate: amounts, labels, the math and its citations (EXP-05). */
export function calculation(
  line: Line,
  estimate: Estimate,
  note: string,
  ruleName: (id: string) => string,
  citations: ReadonlyMap<string, Schemas['SourceResponse']>,
): string {
  const out: string[] = [];
  const input = line.input;
  const modifiers = (input.modifiers ?? []).join(' ');
  out.push(
    `Line ${line.id}: ${input.code ?? ''}${modifiers ? ` ${modifiers}` : ''}, date of service ${estimate.facts.dateOfService}`,
  );
  out.push(
    systemName(estimate.paymentSystem) +
      (estimate.setting ? `, ${settingName(estimate.setting)}` : '') +
      (estimate.qpStatus ? `, ${qpStatusName(estimate.qpStatus)}` : ''),
  );
  for (const kind of amountKinds) {
    const amount = estimate.amounts[kind] as Schemas['AmountBody'] | undefined;
    if (!amount) {
      continue;
    }
    out.push(`${amountName(kind)}: ${amountText(amount)}`);
  }
  if (line.coverage) {
    out.push(
      line.coverage.text + (line.coverage.source ? ` (${sourceText(line.coverage.source)})` : ''),
    );
  }
  out.push(estimate.facts.dateBasis.text);
  out.push(placeOf(estimate));
  for (const d of estimate.facts.defaults) {
    out.push(d.text);
  }
  for (const a of [...line.attention, ...estimate.attention]) {
    out.push(`Attention: ${a.text}`);
  }
  if (estimate.trace?.length) {
    out.push('', 'The math');
    for (const step of estimate.trace) {
      const scenario = step.case ? ` (${scenarioName(step.case)})` : '';
      out.push(`${String(step.step)}. ${ruleName(step.rule)}${scenario}`);
      const taken = step.operation === 'take' ? step.inputs.at(0)?.name : undefined;
      out.push(`   ${step.result.name} = ${taken ?? step.formula}`);
      out.push(`   ${numbers(step)}`);
      for (const value of [...step.inputs, ...step.facts]) {
        if (value.source.kind !== 'step') {
          out.push(`   ${value.name}: ${shown(value)} (${sourceText(value.source)})`);
        }
      }
      for (const method of new Set(step.inputs.flatMap((v) => v.source.method ?? []))) {
        out.push(`   ${method}`);
      }
    }
  }
  const files = new Set<string>();
  const policies = new Map<string, Source>();
  for (const step of estimate.trace ?? []) {
    for (const value of [...step.inputs, ...step.facts]) {
      if (value.source.kind === 'file' && value.source.sourceId) {
        files.add(value.source.sourceId);
      } else if (value.source.kind === 'policy' && value.source.url) {
        policies.set(value.source.url, value.source);
      }
    }
  }
  if (files.size + policies.size > 0) {
    out.push('', 'Sources');
    for (const id of files) {
      const c = citations.get(id);
      out.push(
        c
          ? `${c.publisher} ${c.datasetTitle}, ${c.release}, ${c.file}${c.suppliedBy === 'import' ? ', supplied by an Admin' : ''}: ${c.url ?? c.landingPage} (retrieved ${c.retrieved.slice(0, 10)}, SHA-256 ${c.sha256})`
          : `File ${id}: its citation could not be read.`,
      );
    }
    for (const [url, p] of policies) {
      out.push(
        `${p.title ?? p.name ?? ''}: ${url}${p.retrieved ? ` (retrieved ${p.retrieved})` : ''}`,
      );
    }
  }
  out.push('', note);
  return out.join('\n');
}

/** An amount as text: its value, each scenario, or why it is unavailable. */
export function amountText(amount: Schemas['AmountBody']): string {
  if (amount.status === 'scenarios') {
    return (amount.scenarios ?? [])
      .map((s) => `${scenarioName(s.deductible)} ${dollars(s.value)}`)
      .join('; ');
  }
  if (amount.status === 'available' && amount.value) {
    return dollars(amount.value);
  }
  return `Unavailable${amount.reason ? `: ${amount.reason.text}` : ''}`;
}
