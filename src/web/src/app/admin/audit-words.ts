import { hoursOf } from './duration';

/** One value an Admin's action changed. */
export interface Change {
  readonly name: string;
  readonly was: string;
  readonly now: string;
}

/** Identifiers kept for support: they say nothing to a person, and stay in the full record. */
const internal: ReadonlySet<string> = new Set([
  'acceptance',
  'command',
  'license',
  'reviewedEvent',
  'sha256',
]);

/** "bulkJobHours" as "Bulk job hours". */
export function named(key: string): string {
  const words = key
    .replace(/_/g, ' ')
    .replace(/([a-z0-9])([A-Z])/g, '$1 $2')
    .toLowerCase();
  return words.charAt(0).toUpperCase() + words.slice(1);
}

/** A duration as the API writes it, in words: "1.12:00:00" as "1 day 12 hours". */
export function lasting(duration: string): string {
  const minutes = Math.round(hoursOf(duration) * 60);
  const parts: [number, string][] = [
    [Math.floor(minutes / 1440), 'day'],
    [Math.floor(minutes / 60) % 24, 'hour'],
    [minutes % 60, 'minute'],
  ];
  return (
    parts
      .filter(([n]) => n > 0)
      .map(([n, unit]) => `${String(n)} ${unit}${n === 1 ? '' : 's'}`)
      .join(' ') || '0 minutes'
  );
}

function said(value: unknown): string {
  if (value === null || value === undefined || value === '') {
    return 'nothing';
  }
  if (typeof value === 'boolean') {
    return value ? 'yes' : 'no';
  }
  if (Array.isArray(value)) {
    return value.length === 0 ? 'nothing' : value.map(said).join(', ');
  }
  if (typeof value === 'string' && /^(\d+\.)?\d{2}:\d{2}:\d{2}$/.test(value)) {
    return lasting(value);
  }
  return typeof value === 'string' ? value : JSON.stringify(value);
}

function flat(value: unknown, path: string, into: Map<string, unknown>): Map<string, unknown> {
  if (typeof value === 'object' && value !== null && !Array.isArray(value)) {
    for (const [key, inner] of Object.entries(value)) {
      if (!internal.has(key)) {
        flat(inner, path ? `${path}: ${named(key).toLowerCase()}` : named(key), into);
      }
    }
  } else if (path) {
    into.set(path, value);
  }
  return into;
}

/** What an action changed, each value as it was and as it is now; values it left alone are not listed. */
export function changesOf(oldValue: unknown, newValue: unknown): Change[] {
  const [before, after] = [flat(oldValue, '', new Map()), flat(newValue, '', new Map())];
  // An action that records only what it was asked about, such as keeping a release, set nothing to nothing.
  const partial = typeof newValue === 'object' && newValue !== null;
  return (
    [...new Set([...before.keys(), ...after.keys()])]
      .map((name) => ({ name, was: said(before.get(name)), now: said(after.get(name)) }))
      // A value only one side records, such as the state a retry was asked in, was not changed to nothing.
      .filter((c) => c.was !== c.now && !(partial && !after.has(c.name)))
  );
}

/** What an action was about, without the identifiers in it. */
export function subjectOf(subject: string): string {
  return subject.replace(/\s*\b[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}\b/gi, '').trim();
}
