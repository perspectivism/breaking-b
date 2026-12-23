import type { LineDraft, Worksheet } from './model';

// The words the worksheet says when lines and fields change (WS-06).

const lineFields: Record<Exclude<keyof LineDraft, 'key' | 'uploadMarked'>, string> = {
  charge: 'charge',
  code: 'code',
  dateOfService: 'date of service',
  modifiers: 'modifiers',
  patients: 'patients on the trip',
  qpStatus: 'qualifying participant status',
  rateFinding: 'chosen web rate',
  rateSystem: 'payment system for your rate',
  rentalMonth: 'rental month',
  session: 'same session',
  suppliedRate: 'your rate',
  units: 'units',
  zip: 'ZIP code',
};

const worksheetFields: Record<Exclude<keyof Worksheet, 'lines' | 'uploadMarked'>, string> = {
  cbsa: 'CBSA',
  ccn: 'CCN',
  deductible: 'Part B deductible',
  mipsPercent: 'MIPS percent',
  participation: 'Medicare participation',
  providerType: 'practitioner',
  publishedAsOf: 'published as of',
  qpStatus: 'qualifying participant status',
  setting: 'place of service',
  state: 'state',
  zip: 'ZIP code',
};

/** The fields an Undo or Redo changed, as said: "line 2 units", "ZIP code". */
export function fieldChanges(before: Worksheet, after: Worksheet): string[] {
  const said: string[] = [];
  for (const [field, name] of Object.entries(worksheetFields)) {
    const f = field as keyof Worksheet;
    if (JSON.stringify(before[f]) !== JSON.stringify(after[f])) {
      said.push(name);
    }
  }
  after.lines.forEach((line, i) => {
    const was = before.lines.find((l) => l.key === line.key);
    if (was) {
      const names = Object.entries(lineFields)
        .filter(([field]) => {
          const f = field as keyof LineDraft;
          return JSON.stringify(was[f]) !== JSON.stringify(line[f]);
        })
        .map(([, name]) => name);
      if (names.length > 0) {
        said.push(`line ${String(i + 1)} ${andList(names)}`);
      }
    }
  });
  return said;
}

/** Whether two worksheets hold the same lines, in the same order. */
export function sameLines(a: readonly LineDraft[], b: readonly LineDraft[]): boolean {
  return a.length === b.length && a.every((line, i) => line.key === b[i]?.key);
}

/** "a", "a and b", "a, b and c". */
export function andList(names: readonly string[]): string {
  return names.length < 2
    ? (names[0] ?? '')
    : `${names.slice(0, -1).join(', ')} and ${names.at(-1) ?? ''}`;
}

/** "a", "a or b", "a, b or c". */
export function orList(names: readonly string[]): string {
  return names.length < 2
    ? (names[0] ?? '')
    : `${names.slice(0, -1).join(', ')} or ${names.at(-1) ?? ''}`;
}

/** Field names as said: "a Charge field", "Charge and Rental month fields". */
export function fieldNames(names: readonly string[]): string {
  return names.length === 1
    ? `a ${names[0] ?? ''} field`
    : `${names.slice(0, -1).join(', ')} and ${names.at(-1) ?? ''} fields`;
}
