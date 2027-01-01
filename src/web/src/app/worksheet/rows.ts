import Papa from 'papaparse';
import type { Schemas } from '../api/api';
import { inputShapes } from '../core/input-shapes';
import { amountName, freeText } from '../results/view';
import { sourceText } from '../shared/source-text';
import {
  type LineDraft,
  type LineField,
  holds,
  matches,
  money,
  newLine,
  normalize,
  plain,
} from './model';
import { distinctModifiers } from './modifier-choices';

/** The pricing columns a paste or a CSV file may bring in (WS-05); every other column is dropped in the browser. */
export type Kept = 'code' | 'modifiers' | 'units' | 'dateOfService' | 'zip' | 'charge';

/** The most text a paste or a file may hold, so a stray paste cannot stall the page. */
export const mostCharacters = 1_000_000;

// Header names, compared in lowercase with punctuation as spaces.
const headers: Readonly<Partial<Record<string, Kept>>> = {
  billed: 'charge',
  'billed amount': 'charge',
  charge: 'charge',
  charges: 'charge',
  code: 'code',
  cpt: 'code',
  'cpt code': 'code',
  'cpt hcpcs': 'code',
  'cpt hcpcs code': 'code',
  date: 'dateOfService',
  'date of service': 'dateOfService',
  dos: 'dateOfService',
  hcpcs: 'code',
  'hcpcs code': 'code',
  'hcpcs cpt': 'code',
  'hcpcs cpt code': 'code',
  mod: 'modifiers',
  modifier: 'modifiers',
  'modifier 1': 'modifiers',
  'modifier 2': 'modifiers',
  'modifier 3': 'modifiers',
  'modifier 4': 'modifiers',
  modifiers: 'modifiers',
  'postal code': 'zip',
  'proc code': 'code',
  procedure: 'code',
  'procedure code': 'code',
  qty: 'units',
  quantity: 'units',
  'service date': 'dateOfService',
  'submitted charge': 'charge',
  unit: 'units',
  units: 'units',
  zip: 'zip',
  'zip code': 'zip',
  zipcode: 'zip',
};

const keptNames: Readonly<Record<Kept, string>> = {
  charge: 'charge',
  code: 'code',
  dateOfService: 'date of service',
  modifiers: 'modifiers',
  units: 'units',
  zip: 'ZIP code',
};

export interface Column {
  readonly letter: string;
  readonly header: string;
  readonly kept: Kept | null;
}

export interface Cell {
  readonly letter: string;
  readonly kept: Kept;
  readonly text: string;
  readonly error: string | null;
}

export interface Row {
  /** The row's number in the paste or file, counting the header row. */
  readonly number: number;
  readonly cells: readonly Cell[];
  /** The line it adds; null when a cell failed, so nothing from it is sent. */
  readonly line: LineDraft | null;
}

export interface Parsed {
  readonly columns: readonly Column[];
  readonly rows: readonly Row[];
  /** Why nothing can be added, if so. */
  readonly problem: string | null;
}

/** A spreadsheet column's letters: 1 is A, 27 is AA. */
export function letter(position: number): string {
  let n = position;
  let out = '';
  while (n > 0) {
    const r = (n - 1) % 26;
    out = String.fromCharCode(65 + r) + out;
    n = Math.floor((n - 1) / 26);
  }
  return out;
}

/**
 * Reads rows copied from a spreadsheet (tab-separated) or a CSV file. The first row must name the columns. Every
 * cell is read as text, so leading zeros stay; only recognized pricing columns are kept, each checked by the field
 * rules the server applies (DSN-09). A row without a date takes `date`, and its upload mark when `dateMarked` (WS-05).
 */
export function parseRows(text: string, date: string, dateMarked = false): Parsed {
  if (text.length > mostCharacters) {
    return {
      columns: [],
      rows: [],
      problem: 'This is too much to paste or import at once. Use a bulk job.',
    };
  }
  const parsed = Papa.parse<string[]>(text.replace(/^\uFEFF/, ''), { skipEmptyLines: 'greedy' });
  const head = parsed.data.at(0);
  const body = parsed.data.slice(1);
  if (!head) {
    return { columns: [], rows: [], problem: 'There is nothing to add.' };
  }
  const columns = head.map((h, i): Column => {
    const name = h
      .trim()
      .toLowerCase()
      .replace(/[^a-z0-9]+/g, ' ')
      .trim();
    return {
      letter: letter(i + 1),
      header: h.trim(),
      kept: headers[name] ?? null,
    };
  });
  if (!columns.some((c) => c.kept === 'code')) {
    return {
      columns,
      rows: [],
      problem:
        'No code column was found. The first row must name the columns, such as code, modifiers, units, date of service, ZIP code and charge.',
    };
  }
  const rows = body.map((cells, i) => row(i + 2, cells, columns, date, dateMarked));
  return {
    columns,
    rows,
    problem: rows.length === 0 ? 'There are no rows under the column names.' : null,
  };
}

function row(
  number: number,
  values: readonly string[],
  columns: readonly Column[],
  date: string,
  dateMarked: boolean,
): Row {
  const cells: Cell[] = [];
  const fields: { -readonly [K in Kept]?: string } & { modifiers?: string } = {};
  let modifiers: string[] = [];
  columns.forEach((column, i) => {
    if (!column.kept) {
      return;
    }
    const text = values[i] ?? '';
    const checked = check(column.kept, text);
    cells.push({ letter: column.letter, kept: column.kept, text, error: checked.error });
    if (column.kept === 'modifiers') {
      modifiers.push(...checked.values);
    } else if (checked.values.length > 0) {
      fields[column.kept] = checked.values[0];
    }
  });
  const code = cells.find((c) => c.kept === 'code');
  if (code && code.text.trim() === '' && !code.error) {
    cells[cells.indexOf(code)] = { ...code, error: inputShapes.code.message };
  }
  modifiers = distinctModifiers(modifiers);
  if (modifiers.length > inputShapes.modifier.most) {
    const first = cells.find((c) => c.kept === 'modifiers');
    if (first) {
      cells[cells.indexOf(first)] = { ...first, error: inputShapes.modifier.message };
    }
  }
  if (cells.some((c) => c.error)) {
    return { number, cells, line: null };
  }
  // A date taken from the worksheet keeps the mark it has there: a pasted date is still one (WS-05).
  const marked = [
    ...new Set([
      ...cells.filter((c) => c.text.trim() !== '').map((c) => c.kept),
      ...(fields.dateOfService === undefined && dateMarked ? (['dateOfService'] as const) : []),
    ]),
  ] as LineField[];
  return {
    number,
    cells,
    line: newLine({
      code: fields.code ?? '',
      modifiers,
      dateOfService: fields.dateOfService ?? date,
      units: fields.units ?? '',
      zip: fields.zip ?? '',
      charge: fields.charge ?? '',
      uploadMarked: marked,
    }),
  };
}

// A cell checked as text by the field's rule: its values to keep, or its error.
function check(kept: Kept, text: string): { values: string[]; error: string | null } {
  const trimmed = text.trim();
  if (trimmed === '') {
    return { values: [], error: null };
  }
  switch (kept) {
    case 'code':
      return matches(inputShapes.code, trimmed)
        ? { values: [normalize(inputShapes.code, trimmed)], error: null }
        : { values: [], error: inputShapes.code.message };
    case 'modifiers': {
      const all = trimmed.split(/[\s,]+/).filter(Boolean);
      return all.every((m) => matches(inputShapes.modifier, m))
        ? { values: all.map((m) => normalize(inputShapes.modifier, m)), error: null }
        : { values: [], error: inputShapes.modifier.message };
    }
    case 'units':
      return holds(inputShapes.units, plain(trimmed))
        ? { values: [plain(trimmed)], error: null }
        : { values: [], error: inputShapes.units.message };
    case 'zip':
      return matches(inputShapes.zip, trimmed)
        ? { values: [trimmed], error: null }
        : { values: [], error: inputShapes.zip.message };
    case 'charge':
      return matches(inputShapes.money, money(trimmed))
        ? { values: [money(trimmed)], error: null }
        : { values: [], error: inputShapes.money.message };
    case 'dateOfService': {
      const day = isoDate(trimmed);
      return day
        ? { values: [day], error: null }
        : { values: [], error: 'Enter the date as 2026-05-01 or 5/1/2026.' };
    }
  }
}

/** A real calendar date, from 2026-05-01 or 5/1/2026, as YYYY-MM-DD; or null. */
export function isoDate(text: string): string | null {
  let match = /^(\d{4})-(\d{1,2})-(\d{1,2})$/.exec(text);
  let [year, month, day] = match ? [match[1], match[2], match[3]] : ['', '', ''];
  if (!match) {
    match = /^(\d{1,2})\/(\d{1,2})\/(\d{4})$/.exec(text);
    if (!match) {
      return null;
    }
    [month, day, year] = [match[1], match[2], match[3]];
  }
  const iso = `${year}-${month.padStart(2, '0')}-${day.padStart(2, '0')}`;
  const parsed = new Date(`${iso}T00:00:00Z`);
  return !Number.isNaN(parsed.getTime()) && parsed.toISOString().startsWith(iso) ? iso : null;
}

/** The kept and dropped column names, for the preview. */
export function columnSummary(columns: readonly Column[]): { kept: string[]; dropped: string[] } {
  return {
    kept: [...new Set(columns.flatMap((c) => (c.kept ? [keptNames[c.kept]] : [])))],
    dropped: columns.filter((c) => !c.kept).map((c) => c.header || `column ${c.letter}`),
  };
}

/**
 * The last priced estimate as CSV (WS-05): each line's inputs and amounts, with its primary description (DESC-05)
 * and CMS's coverage indicator with its source (CODE-06). Every estimate on screen is a row, told apart by its setting
 * and qualifying status (PS-04, ADJ-10) and by whether it is for the requested date, provisional (ENG-12) or priced
 * with a supplied rate (ENG-13).
 * Codes, modifiers and ZIP codes stay text; a value a spreadsheet would run as a formula is escaped (BULK-07).
 */
export function exportCsv(
  result: Pick<Schemas['PriceResponse'], 'lines' | 'note'> &
    Partial<Pick<Schemas['PriceResponse'], 'provisional' | 'supplied'>>,
  describe: (code: string, date: string | null | undefined) => string,
  label: string,
): string {
  const note = result.note;
  // Column names are a file layout: they stay fixed when the on-screen labels change.
  const scenarios = ['met', 'notMet'] as const;
  const column = { met: 'deductible_met', notMet: 'deductible_not_met' } as const;
  const header = [
    'line',
    'estimate',
    'code',
    'description',
    'modifiers',
    'date_of_service',
    'units',
    'zip',
    'charge',
    'coverage',
    'coverage_source',
    'payment_system',
    'setting',
    'qp_status',
    'fee_schedule_amount',
    'allowed_amount',
    'medicare_payment',
    ...scenarios.map((s) => `medicare_payment_${column[s]}`),
    'patient_responsibility',
    ...scenarios.map((s) => `patient_responsibility_${column[s]}`),
    'cost_sharing',
    'date_basis',
    'unavailable',
    'attention',
    'label',
    'note',
  ];
  const value = (amount: Schemas['AmountBody'] | undefined, scenario: string | null): string => {
    if (!amount) {
      return '';
    }
    if (scenario === null) {
      return amount.status === 'available' ? (amount.value ?? '') : '';
    }
    return amount.scenarios?.find((s) => s.deductible === scenario)?.value ?? '';
  };
  const rows: string[][] = [];
  const sets = [
    ['requested', result.lines],
    ['provisional', result.provisional?.lines ?? []],
    ['supplied', result.supplied?.lines ?? []],
  ] as const;
  // A line another estimate does not price is already a row of the requested one, unless it says more of why.
  const said = new Set(result.lines.map((l) => `${l.id} ${l.unavailable?.text ?? ''}`));
  for (const [estimate, lines] of sets) {
    for (const line of lines) {
      const why = line.unavailable?.text;
      if (
        estimate !== 'requested' &&
        line.estimates.length === 0 &&
        (!why || said.has(`${line.id} ${why}`))
      ) {
        continue;
      }
      rows.push(...lineRows(line, estimate));
    }
  }
  return `${Papa.unparse({ fields: header, data: rows }, { escapeFormulae: true, newline: '\r\n' })}\r\n`;

  function lineRows(line: Schemas['LineBodyResult'], estimate: string): string[][] {
    const rows: string[][] = [];
    const input = line.input;
    const base = [
      line.id,
      estimate,
      input.code ?? '',
      describe(input.code ?? '', input.dateOfService),
      (input.modifiers ?? []).join(' '),
      input.dateOfService ?? '',
      input.units === null || input.units === undefined ? '' : String(input.units),
      input.location?.zip ?? '',
      input.charge ?? '',
      line.coverage?.text ?? '',
      line.coverage?.source ? sourceText(line.coverage.source) : '',
    ];
    if (line.estimates.length === 0) {
      rows.push([
        ...base,
        ...Array<string>(12).fill(''),
        estimate === 'requested' ? line.dateBasis.text : '',
        line.unavailable?.text ?? '',
        // With no estimate to carry the not-covered item, the status comes from the coverage (CODE-06, DSN-06).
        [
          ...(line.coverage?.notCovered ? ['Not covered.'] : []),
          ...line.attention.map((a) => a.text).filter((t) => t !== line.unavailable?.text),
        ].join(' '),
        label,
        note,
      ]);
    }
    for (const e of line.estimates) {
      const unavailable = Object.entries(e.amounts)
        .filter(([, a]) => a.status === 'unavailable')
        .map(([k, a]) => `${amountName(k)}: ${a.reason?.text ?? 'unavailable'}`);
      rows.push([
        ...base,
        e.paymentSystem,
        e.setting ?? '',
        e.qpStatus ?? '',
        value(e.amounts['feeSchedule'], null),
        value(e.amounts['allowed'], null),
        value(e.amounts['medicarePayment'], null),
        ...scenarios.map((s) => value(e.amounts['medicarePayment'], s)),
        value(e.amounts['patientResponsibility'], null),
        ...scenarios.map((s) => value(e.amounts['patientResponsibility'], s)),
        freeText(e),
        e.facts.dateBasis.text,
        unavailable.join('; '),
        [...line.attention, ...e.attention].map((a) => a.text).join(' '),
        label,
        note,
      ]);
    }
    return rows;
  }
}
