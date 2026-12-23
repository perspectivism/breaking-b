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
  return [...new Set([...before.keys(), ...after.keys()])]
    .map((name) => ({ name, was: said(before.get(name)), now: said(after.get(name)) }))
    .filter((c) => c.was !== c.now);
}

/** What an action was about, without the identifiers in it. */
export function subjectOf(subject: string): string {
  return subject.replace(/\s*\b[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}\b/gi, '').trim();
}
