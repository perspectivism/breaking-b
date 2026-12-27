import type { Schemas } from '../api/api';
import { inputShapes, type Shape } from '../core/input-shapes';
import { ungrouped } from '../shared/typed';
import { distinctModifiers } from './modifier-choices';

/** A line's typed fields. Values stay as typed text, so an entry is never lost to parsing (DSN-09). */
export type LineField =
  | 'code'
  | 'modifiers'
  | 'dateOfService'
  | 'units'
  | 'zip'
  | 'charge'
  | 'rentalMonth'
  | 'patients'
  | 'session'
  | 'qpStatus'
  | 'suppliedRate'
  | 'rateFinding';

/** The worksheet's own fields, which apply to every line. */
export type WorksheetField =
  | 'zip'
  | 'state'
  | 'setting'
  | 'cbsa'
  | 'ccn'
  | 'deductible'
  | 'providerType'
  | 'participation'
  | 'qpStatus'
  | 'mipsPercent';

/** The worksheet's settings about who provided the services, sent as typed; empty when not set (WS-03). */
/** The most lines one worksheet prices at once, as the REST API allows; more are a bulk job. */
export const mostLines = 50;

export const clinicianFields = [
  'providerType',
  'participation',
  'qpStatus',
  'mipsPercent',
] as const;

export type ClinicianField = (typeof clinicianFields)[number];

export type DeductibleStatus = 'unknown' | 'met' | 'notMet' | 'partlyMet';

export interface Deductible {
  readonly status: DeductibleStatus;
  readonly remaining: string;
}

export interface LineDraft {
  /** Stable while the page is open; never sent. */
  readonly key: string;
  readonly code: string;
  readonly modifiers: readonly string[];
  readonly dateOfService: string;
  readonly units: string;
  /** The line's own ZIP code; empty for the worksheet's. */
  readonly zip: string;
  readonly charge: string;
  readonly rentalMonth: string;
  readonly patients: string;
  readonly session: string;
  /** qp or notQp for this line alone (ADJ-10); empty for the worksheet's. */
  readonly qpStatus: string;
  /** A rate the user typed for one unit, used only in a separate, labeled estimate (ENG-13). */
  readonly suppliedRate: string;
  /** The payment system that rate is for, from the result that offered it. */
  readonly rateSystem: string;
  /** A web lookup finding chosen with Use this rate (AI-04, ENG-13); the server reads its amount. */
  readonly rateFinding: string;
  /** Fields that came from an upload (WS-05). Edits keep the mark; duplicates inherit it. */
  readonly uploadMarked: readonly LineField[];
}

export interface Worksheet {
  readonly lines: readonly LineDraft[];
  readonly zip: string;
  /** A state chosen when the ZIP code is not in the CMS file (GEO-04); used instead of the ZIP code. */
  readonly state: string;
  /**
   * facility, nonFacility, asc or outpatientHospital (WS-03, PS-04, PS-06); empty when not known, which shows facility
   * and non-facility.
   */
  readonly setting: string;
  /**
   * The core-based statistical area, as typed: an ambulatory surgical center's (PS-ASC), or a hospital outpatient
   * department's area when its CCN is not known (PS-06); sent only with those settings.
   */
  readonly cbsa: string;
  /** The hospital's CMS Certification Number, as typed or chosen (PS-06); sent only for a hospital outpatient department. */
  readonly ccn: string;
  /** By calendar year. */
  readonly deductible: Readonly<Record<string, Deductible>>;
  /** Who provided the services (ADJ-01): an API name, or empty for a physician. */
  readonly providerType: string;
  /** participating, nonParticipating or nonAssigned (ADJ-02); empty for participating. */
  readonly participation: string;
  /** qp or notQp (ADJ-10); empty when unknown. */
  readonly qpStatus: string;
  /** The clinician's MIPS adjustment in percent, as typed (ADJ-04). */
  readonly mipsPercent: string;
  readonly uploadMarked: readonly WorksheetField[];
}

export const emptyWorksheet: Worksheet = {
  lines: [],
  zip: '',
  state: '',
  setting: '',
  cbsa: '',
  ccn: '',
  deductible: {},
  providerType: '',
  participation: '',
  qpStatus: '',
  mipsPercent: '',
  uploadMarked: [],
};

/** A new claim at the same office: where services are given stays, unless it came with an upload; all else is empty. */
export function nextClaim(ws: Worksheet): Worksheet {
  const kept = (field: 'cbsa' | 'ccn' | 'setting' | 'state' | 'zip') =>
    ws.uploadMarked.includes(field) ? emptyWorksheet[field] : ws[field];
  return {
    ...emptyWorksheet,
    cbsa: kept('cbsa'),
    ccn: kept('ccn'),
    setting: kept('setting'),
    state: kept('state'),
    zip: kept('zip'),
  };
}

/** The fields tied to a code: a new code clears them in the same edit (WS-04). */
export const codeFields: readonly LineField[] = [
  'modifiers',
  'units',
  'rentalMonth',
  'patients',
  'charge',
  'suppliedRate',
  'rateFinding',
];

let keys = 0;

/** A new line's key, unique in this page. */
export function newKey(): string {
  keys += 1;
  return `l${Date.now().toString(36)}${keys.toString(36)}`;
}

export function newLine(fields: Partial<LineDraft> = {}): LineDraft {
  return {
    key: newKey(),
    code: '',
    modifiers: [],
    dateOfService: today(),
    units: '',
    zip: '',
    charge: '',
    rentalMonth: '',
    patients: '',
    session: '',
    qpStatus: '',
    suppliedRate: '',
    rateSystem: '',
    rateFinding: '',
    uploadMarked: [],
    ...fields,
  };
}

/** Today in the browser's time zone, as YYYY-MM-DD: the default date of service (WS-01). */
export function today(now = new Date()): string {
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${String(now.getFullYear())}-${pad(now.getMonth() + 1)}-${pad(now.getDate())}`;
}

// Edits. Each returns a new worksheet.

/** What a web rate was looked up for, besides the code: changing one stops using it (ENG-13). */
const rateQualifiers = ['modifiers', 'dateOfService', 'zip'] as const;

export function setLine(ws: Worksheet, key: string, change: Partial<LineDraft>): Worksheet {
  return {
    ...ws,
    lines: ws.lines.map((l) => {
      if (l.key !== key) {
        return l;
      }
      const next = { ...l, ...change, key };
      const moved =
        l.rateFinding !== '' &&
        change.rateFinding === undefined &&
        rateQualifiers.some((f) => String(l[f]) !== String(next[f]));
      return moved ? { ...next, rateFinding: '' } : next;
    }),
  };
}

/**
 * Sets the worksheet's ZIP code or state. A web rate chosen on a line that uses the worksheet's place was looked up for
 * the old one, so it stops being used (ENG-13).
 */
export function setPlace(
  ws: Worksheet,
  change: { readonly zip?: string; readonly state?: string },
): Worksheet {
  const next = { ...ws, ...change };
  if (next.zip === ws.zip && next.state === ws.state) {
    return ws;
  }
  return {
    ...next,
    lines: ws.lines.map((l) =>
      l.zip === '' && l.rateFinding !== '' ? { ...l, rateFinding: '' } : l,
    ),
  };
}

/** A new code clears the inputs tied to the old one, unless the code is unchanged. */
export function setCode(ws: Worksheet, key: string, code: string): Worksheet {
  const line = ws.lines.find((l) => l.key === key);
  if (!line || line.code === code) {
    return ws;
  }
  const cleared: Partial<LineDraft> = {
    code,
    modifiers: [],
    units: '',
    rentalMonth: '',
    patients: '',
    charge: '',
    suppliedRate: '',
    rateSystem: '',
    rateFinding: '',
  };
  return setLine(ws, key, cleared);
}

/**
 * A new line after the last, on its date of service (today on an empty worksheet). A date copied from a value the
 * upload gave keeps its upload mark, so it is still reviewed as one (WS-07).
 */
export function nextLine(ws: Worksheet, fields: Partial<LineDraft> = {}): LineDraft {
  const last = ws.lines.at(-1);
  return newLine({
    dateOfService: last?.dateOfService ?? today(),
    uploadMarked: last?.uploadMarked.includes('dateOfService') ? ['dateOfService'] : [],
    ...fields,
  });
}

export function insertLine(ws: Worksheet, line: LineDraft, index: number): Worksheet {
  const lines = [...ws.lines];
  lines.splice(Math.min(index, lines.length), 0, line);
  return { ...ws, lines };
}

export function removeLine(ws: Worksheet, key: string): Worksheet {
  return { ...ws, lines: ws.lines.filter((l) => l.key !== key) };
}

/** A copy below the original, with its upload marks. */
export function duplicateLine(ws: Worksheet, key: string): Worksheet {
  const index = ws.lines.findIndex((l) => l.key === key);
  if (index < 0) {
    return ws;
  }
  return insertLine(ws, { ...ws.lines[index], key: newKey() }, index + 1);
}

// Comparison: the estimate is current only when every input matches (WS-07).

export function same(a: Worksheet, b: Worksheet): boolean {
  return JSON.stringify(a) === JSON.stringify(b);
}

export function sameLine(a: LineDraft, b: LineDraft): boolean {
  return JSON.stringify(a) === JSON.stringify(b);
}

/** A line with nothing typed in it yet, whatever its date. */
export function blankLine(line: LineDraft): boolean {
  return sameLine(line, newLine({ key: line.key, dateOfService: line.dateOfService }));
}

export function hasUploadMarks(ws: Worksheet): boolean {
  return ws.uploadMarked.length > 0 || ws.lines.some((l) => l.uploadMarked.length > 0);
}

/** What changed since the worksheet was last priced: markers that clear when a value returns (WS-07). */
export interface Markers {
  /** Lines added since pricing. */
  readonly added: ReadonlySet<string>;
  /** Changed fields, by line key. */
  readonly changed: ReadonlyMap<string, ReadonlySet<LineField>>;
  readonly worksheet: ReadonlySet<WorksheetField>;
  /** Whether anything differs from the last priced inputs. */
  readonly pending: boolean;
}

const lineFields: readonly LineField[] = [
  'code',
  'modifiers',
  'dateOfService',
  'units',
  'zip',
  'charge',
  'rentalMonth',
  'patients',
  'session',
  'qpStatus',
  'suppliedRate',
  'rateFinding',
];

export function markers(current: Worksheet, priced: Worksheet | null): Markers {
  if (!priced) {
    return { added: new Set(), changed: new Map(), worksheet: new Set(), pending: false };
  }
  const before = new Map(priced.lines.map((l) => [l.key, l]));
  const added = new Set<string>();
  const changed = new Map<string, Set<LineField>>();
  for (const line of current.lines) {
    const old = before.get(line.key);
    if (!old) {
      added.add(line.key);
      continue;
    }
    const fields = lineFields.filter((f) => JSON.stringify(line[f]) !== JSON.stringify(old[f]));
    if (fields.length > 0) {
      changed.set(line.key, new Set(fields));
    }
  }
  const worksheet = new Set<WorksheetField>(
    (['zip', 'state', 'setting', 'cbsa', 'ccn', 'deductible', ...clinicianFields] as const).filter(
      (f) => JSON.stringify(current[f]) !== JSON.stringify(priced[f]),
    ),
  );
  return { added, changed, worksheet, pending: !same(current, priced) };
}

// Validation: only malformed input blocks pricing; missing input prices as a labeled estimate (WS-07, ENG-07).

export interface FieldProblem {
  /** The line's key, or null for a worksheet field. */
  readonly line: string | null;
  /** A year's deductible has a field of its own, such as `remaining-2027`: a claim can span two. */
  readonly field: LineField | WorksheetField | `remaining-${string}`;
  readonly message: string;
}

/** The value as stored: trimmed, and in uppercase where the field is. */
export function normalize(shape: Shape, text: string): string {
  const trimmed = text.trim();
  return shape.upper ? trimmed.toUpperCase() : trimmed;
}

export function matches(shape: Shape, text: string): boolean {
  return new RegExp(shape.pattern ?? '').test(normalize(shape, text));
}

/** Whether typed text is a number within the field's bounds and precision. */
export function holds(shape: Shape, text: string): boolean {
  const trimmed = text.trim();
  if (!/^-?\d+(\.\d+)?$/.test(trimmed)) {
    return false;
  }
  const value = Number(trimmed);
  const places = trimmed.includes('.') ? trimmed.split('.')[1].length : 0;
  return (
    (shape.min === undefined || (shape.minExclusive ? value > shape.min : value >= shape.min)) &&
    (shape.max === undefined || value <= shape.max) &&
    (shape.decimals === undefined || places <= shape.decimals)
  );
}

/** A number as typed, without its thousands separators: "2,000" is "2000", ".5" is "0.5" and "5." is "5". */
export function plain(text: string): string {
  return ungrouped(text.trim())
    .replace(/^\.(?=\d)/, '0.')
    .replace(/(?<=\d)\.$/, '');
}

/** An amount as typed, from an ordinary currency paste: "$1,234.50" becomes "1234.50" (DSN-09). */
export function money(text: string): string {
  return plain(text.trim().replace(/^\$\s*/, ''));
}

export function problems(ws: Worksheet): FieldProblem[] {
  const found: FieldProblem[] = [];
  const add = (line: string | null, field: FieldProblem['field'], message: string) =>
    found.push({ line, field, message });
  for (const line of ws.lines) {
    if (!matches(inputShapes.code, line.code)) {
      add(line.key, 'code', inputShapes.code.message);
    }
    if (
      distinctModifiers(line.modifiers).length > inputShapes.modifier.most ||
      line.modifiers.some((m) => !matches(inputShapes.modifier, m))
    ) {
      add(line.key, 'modifiers', inputShapes.modifier.message);
    }
    if (!wholeDate(line.dateOfService) || Number.isNaN(Date.parse(line.dateOfService))) {
      add(line.key, 'dateOfService', 'Enter the date of service.');
    }
    for (const [field, shape] of [
      ['units', inputShapes.units],
      ['rentalMonth', inputShapes.rentalMonth],
      ['patients', inputShapes.patients],
    ] as const) {
      const text = field === 'units' ? plain(line.units) : line[field];
      if (text.trim() !== '' && !holds(shape, text)) {
        add(line.key, field, shape.message);
      }
    }
    if (line.zip.trim() !== '' && !matches(inputShapes.zip, line.zip)) {
      add(line.key, 'zip', inputShapes.zip.message);
    }
    if (line.charge.trim() !== '' && !matches(inputShapes.money, money(line.charge))) {
      add(line.key, 'charge', inputShapes.money.message);
    }
    if (line.suppliedRate.trim() !== '' && !matches(inputShapes.money, money(line.suppliedRate))) {
      add(line.key, 'suppliedRate', inputShapes.money.message);
    } else if (line.suppliedRate.trim() !== '' && line.rateSystem === '') {
      add(line.key, 'suppliedRate', 'Choose the payment system your rate is for.');
    }
  }
  if (ws.zip.trim() !== '' && !matches(inputShapes.zip, ws.zip)) {
    add(null, 'zip', inputShapes.zip.message);
  }
  if (ws.state.trim() !== '' && !matches(inputShapes.state, ws.state)) {
    add(null, 'state', inputShapes.state.message);
  }
  for (const [year, deductible] of Object.entries(ws.deductible)) {
    if (
      deductible.status === 'partlyMet' &&
      !matches(inputShapes.money, money(deductible.remaining))
    ) {
      add(null, `remaining-${year}`, inputShapes.money.message);
    }
  }
  if (hasArea(ws.setting) && ws.cbsa.trim() !== '' && !matches(inputShapes.cbsa, ws.cbsa)) {
    add(null, 'cbsa', inputShapes.cbsa.message);
  }
  if (
    ws.setting === 'outpatientHospital' &&
    ws.ccn.trim() !== '' &&
    !matches(inputShapes.ccn, normalize(inputShapes.ccn, ws.ccn))
  ) {
    add(null, 'ccn', inputShapes.ccn.message);
  }
  if (ws.mipsPercent.trim() !== '' && !holds(inputShapes.mipsPercent, ws.mipsPercent)) {
    add(null, 'mipsPercent', inputShapes.mipsPercent.message);
  }
  return found;
}

// The request: lines are numbered by position when priced, and mapped back to their keys.

export interface Priceable {
  readonly body: Schemas['PriceRequestBody'];
  /** Line ID in the request, by line key. */
  readonly ids: ReadonlyMap<string, string>;
}

/** The year Medicare began: a date before it is one still being typed, whose year starts as 0002. */
const firstYear = 1966;

/** Whether a date is typed in full, so that something can be asked for it. */
export function wholeDate(date: string): boolean {
  return /^\d{4}-\d{2}-\d{2}$/.test(date) && Number(date.slice(0, 4)) >= firstYear;
}

/** The calendar years the lines' dates of service fall in, for the deductible settings (ADJ-07). */
export function years(ws: Worksheet): string[] {
  return [
    ...new Set(
      ws.lines.filter((l) => wholeDate(l.dateOfService)).map((l) => l.dateOfService.slice(0, 4)),
    ),
  ].sort();
}

export function request(ws: Worksheet): Priceable {
  const ids = new Map(ws.lines.map((l, i) => [l.key, String(i + 1)]));
  // Numbers go as typed text, which the API reads exactly.
  const optional = (text: string) => (text.trim() === '' ? undefined : text.trim());
  const lines = ws.lines.map((l, i): Schemas['LineBody'] => {
    // The line's own ZIP code first; then a state chosen for a ZIP code CMS does not list (GEO-04); then the worksheet's.
    const state = optional(l.zip) ? undefined : optional(normalize(inputShapes.state, ws.state));
    const zip = optional(l.zip) ?? (state ? undefined : optional(ws.zip));
    // The area and the hospital go only with the setting they belong to.
    const cbsa = hasArea(ws.setting) ? optional(ws.cbsa) : undefined;
    const ccn =
      ws.setting === 'outpatientHospital'
        ? optional(normalize(inputShapes.ccn, ws.ccn))
        : undefined;
    return {
      id: String(i + 1),
      code: normalize(inputShapes.code, l.code),
      modifiers: l.modifiers.map((m) => normalize(inputShapes.modifier, m)),
      dateOfService: l.dateOfService,
      units: optional(plain(l.units)),
      location: zip || state || cbsa || ccn ? { zip, state, cbsa, ccn } : undefined,
      charge: optional(money(l.charge)),
      rentalMonth: optional(l.rentalMonth),
      patients: optional(l.patients),
      session: optional(l.session),
      setting: optional(ws.setting),
      qpStatus: optional(l.qpStatus),
      suppliedRate: l.rateFinding
        ? { source: 'web_lookup', findingId: l.rateFinding }
        : optional(l.suppliedRate) && l.rateSystem
          ? {
              amount: money(l.suppliedRate),
              paymentSystem: l.rateSystem,
              source: 'user',
              setting: rateSetting(l.rateSystem, ws.setting),
            }
          : undefined,
      uploadMarked: l.uploadMarked.map((f) => (f === 'zip' ? 'location.zip' : f)),
    };
  });
  const deductible: Record<string, Schemas['DeductibleBody']> = {};
  for (const year of years(ws)) {
    const d = ws.deductible[year] as Deductible | undefined;
    if (d && d.status !== 'unknown') {
      deductible[year] = {
        status: d.status,
        remaining: d.status === 'partlyMet' ? money(d.remaining) : undefined,
      };
    }
  }
  return {
    ids,
    body: {
      lines,
      settings: {
        deductible,
        uploadMarked: [...ws.uploadMarked],
        providerType: optional(ws.providerType),
        participation: optional(ws.participation),
        qpStatus: optional(ws.qpStatus),
        mipsPercent: optional(ws.mipsPercent),
      },
      // The math is shown one click away (RES-06), so every result carries its trace.
      include: ['trace'],
    },
  };
}

/** A reference date the user accepted from an offer, for the lines it covers (ENG-12). */
export interface Accepted {
  readonly date: string;
  /** Line keys. */
  readonly keys: readonly string[];
}

/** Accepted reference dates as the request sends them, for the lines still on the worksheet. */
export function referenceDates(
  accepted: readonly Accepted[],
  ids: ReadonlyMap<string, string>,
): Schemas['AcceptedDateBody'][] {
  return accepted
    .map((a) => ({ date: a.date, lines: a.keys.flatMap((k) => ids.get(k) ?? []) }))
    .filter((a) => a.lines.length > 0);
}

/**
 * Lines whose inputs did not change between two results but whose amounts did, such as after another line was
 * removed from an encounter (WS-07): by line key.
 */
export function repriced(
  before: {
    readonly worksheet: Worksheet;
    readonly lines: readonly Schemas['LineBodyResult'][];
    readonly ids: ReadonlyMap<string, string>;
  },
  after: {
    readonly worksheet: Worksheet;
    readonly lines: readonly Schemas['LineBodyResult'][];
    readonly ids: ReadonlyMap<string, string>;
  },
): Set<string> {
  const amounts = (lines: readonly Schemas['LineBodyResult'][], id: string | undefined) =>
    JSON.stringify(lines.find((l) => l.id === id)?.estimates.map((e) => e.amounts) ?? null);
  const old = new Map(before.worksheet.lines.map((l) => [l.key, l]));
  const found = new Set<string>();
  for (const line of after.worksheet.lines) {
    const was = old.get(line.key);
    if (
      was &&
      sameLine(was, line) &&
      amounts(before.lines, before.ids.get(line.key)) !==
        amounts(after.lines, after.ids.get(line.key))
    ) {
      found.add(line.key);
    }
  }
  return found;
}

/** A line's inputs in the chosen setting, with the settings it can be in. */
export function inSetting(
  any: Schemas['LineInputs'],
  chosen: Schemas['LineInputs'] | undefined,
): Schemas['LineInputs'] {
  if (chosen === undefined) {
    return any;
  }
  return {
    ...chosen,
    optional: [
      ...any.optional.filter((i) => i.input === 'setting'),
      ...chosen.optional.filter((i) => i.input !== 'setting'),
    ],
  };
}

/**
 * The setting a typed rate is for: only the physician fee schedule's rates have one, and an ambulatory surgical
 * center or a hospital takes its facility rate [ENG-13].
 */
function rateSetting(system: string, setting: string): string | undefined {
  if (system !== 'physician-fee-schedule' || setting === '') {
    return undefined;
  }
  return hasArea(setting) || setting === criticalAccess ? 'facility' : setting;
}

/** The setting of a critical access hospital that bills for its clinicians, Medicare's Method II (PS-01). */
export const criticalAccess = 'criticalAccessHospital';

/** The settings whose facility is paid by its area's wage index: an ASC, and a hospital outpatient department without its CCN. */
export function hasArea(setting: string): boolean {
  return setting === 'asc' || setting === 'outpatientHospital';
}
