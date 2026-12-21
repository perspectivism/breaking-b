import { signal } from '@angular/core';
import type { Limit } from '../admin/settings-limits';
import { utcToday } from './when';

/** The text in the field with this element ID, as typed; a number field with something not a number gives "". */
export function typed(id: string): string {
  const field = document.getElementById(id);
  return field instanceof HTMLInputElement ||
    field instanceof HTMLTextAreaElement ||
    field instanceof HTMLSelectElement
    ? field.value
    : '';
}

/** Why a number typed as text is outside its limit, or null; the limits are the server's (settings-limits.ts). */
export function limitProblem(limit: Limit, text: string): string | null {
  const trimmed = text.trim();
  const value = trimmed === '' ? Number.NaN : Number(trimmed);
  const fits =
    Number.isFinite(value) &&
    (limit.minExclusive === true ? value > limit.min : value >= limit.min) &&
    (limit.max === undefined || value <= limit.max) &&
    (limit.whole !== true || Number.isInteger(value));
  return fits ? null : limit.message;
}

/** The server's object ID check (SettingsLimits.ObjectIdProblem), for one ID a line. */
export function objectIdsProblem(text: string): string | null {
  const wrong = text
    .split('\n')
    .map((l) => l.trim())
    .find((l) => l.length > 0 && !/^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(l));
  return wrong === undefined
    ? null
    : `"${wrong}" is not an object ID, which looks like 00000000-0000-0000-0000-000000000000.`;
}

/** The first year the server takes for an uploaded CPT edition (CptActions.UploadAsync). */
export const firstEditionYear = 1966;

/** The last year the server takes for an uploaded CPT edition: next year, in UTC as the server counts. */
export function lastEditionYear(now = new Date()): number {
  return now.getUTCFullYear() + 1;
}

/** The server's edition year check (CptActions.UploadAsync), with its message. */
export function editionYearProblem(text: string, now = new Date()): string | null {
  const year = text.trim() === '' ? Number.NaN : Number(text);
  return Number.isInteger(year) && year >= firstEditionYear && year <= lastEditionYear(now)
    ? null
    : 'Enter the edition year printed on the file.';
}

/** The server's license end date check (CptActions.AcceptAsync): empty, or today or later in UTC. */
export function endsOnProblem(text: string, now = new Date()): string | null {
  return text !== '' && text < utcToday(now) ? 'The license end date has passed.' : null;
}

/** The server's publication cutoff check (ReconciliationEndpoints): a day no later than today in UTC. */
export function cutoffProblem(text: string, now = new Date()): string | null {
  if (text === '') {
    return 'Enter a day.';
  }
  return text > utcToday(now)
    ? "Use today or an earlier day: data published after today doesn't exist yet."
    : null;
}

/** The server's limit on a bulk upload or an attached 835 file (UploadLimits.MostBytes). */
export const jobMostBytes = 100_000_000;

/** The server's limit on an uploaded CPT description file (UploadFormat.MostBytes). */
export const descriptionsMostBytes = 50_000_000;

/** An upload over the server's limit, found before any of it is sent; null when it fits. */
export function sizeProblem(file: Blob, mostBytes: number, message: string): string | null {
  return file.size > mostBytes ? message : null;
}

/**
 * Field errors shown when they help (DSN-09): never while a field is first typed in; checked when the field is left or
 * the form is saved; once shown, checked again on each keystroke, so the error goes as soon as the value is right.
 * Saving with errors shows them all and moves focus to the first; buttons stay enabled.
 */
export class FieldChecks {
  private readonly shown = signal<ReadonlyMap<string, string>>(new Map());

  /** @param check Why the field with this element ID is wrong now, or null. */
  constructor(private readonly check: (id: string) => string | null) {}

  error(id: string): string | null {
    return this.shown().get(id) ?? null;
  }

  /** The IDs to name in aria-describedby: the field's error, if shown, and any hint. */
  describedBy(id: string, hint?: string): string | null {
    const ids = [this.error(id) === null ? null : `${id}-error`, hint ?? null].filter((i) => i);
    return ids.length > 0 ? ids.join(' ') : null;
  }

  leave(id: string): void {
    this.show(id, this.check(id));
  }

  typed(id: string): void {
    if (this.shown().has(id)) {
      this.show(id, this.check(id));
    }
  }

  /** Checks every field before a save: true when all pass; otherwise shows each error and focuses the first. */
  all(ids: readonly string[]): boolean {
    const wrong = ids.map((id) => [id, this.check(id)] as const).filter(([, p]) => p !== null);
    for (const id of ids) {
      this.show(id, wrong.find(([w]) => w === id)?.[1] ?? null);
    }
    if (wrong.length > 0) {
      // After the errors render, so a screen reader reads the field with its error.
      const first = wrong[0][0];
      setTimeout(() => {
        document.getElementById(first)?.focus();
      });
    }
    return wrong.length === 0;
  }

  /** Shows the errors of saved values a limit now refuses, once the fields are drawn; the values are never changed. */
  reveal(ids: readonly string[]): void {
    setTimeout(() => {
      for (const id of ids) {
        const problem = this.check(id);
        if (problem !== null) {
          this.show(id, problem);
        }
      }
    });
  }

  /** Forgets shown errors, as when the form is read again. */
  clear(): void {
    this.shown.set(new Map());
  }

  private show(id: string, problem: string | null): void {
    const next = new Map(this.shown());
    if (problem === null) {
      next.delete(id);
    } else {
      next.set(id, problem);
    }
    this.shown.set(next);
  }
}

/** Private, loopback and link-local IPv4 ranges, which a webhook never reaches (the server's PublicAddress decides). */
const privateIpv4 = [
  /^0\./,
  /^10\./,
  /^100\.(6[4-9]|[7-9][0-9]|1[01][0-9]|12[0-7])\./,
  /^127\./,
  /^169\.254\./,
  /^172\.(1[6-9]|2[0-9]|3[01])\./,
  /^192\.168\./,
];

/** The server's webhook address rules (Webhooks.Problem), with its messages; the server checks again. */
export function webhookProblem(text: string): string | null {
  const address = text.trim();
  if (!URL.canParse(address) || address.length > 2000 || new URL(address).protocol !== 'https:') {
    return 'Enter an https:// address.';
  }
  const url = new URL(address);
  if (url.username !== '' || url.password !== '' || url.port !== '' || address.includes('#')) {
    return 'Use an address on port 443, without a user name or fragment.';
  }
  const host = url.hostname;
  const ipv6 = host.startsWith('[');
  const local = ipv6
    ? /^\[(::1?|f[cd]|fe[89ab])/i.test(host)
    : host === 'localhost' ||
      !host.includes('.') ||
      (/^\d{1,3}(\.\d{1,3}){3}$/.test(host) && privateIpv4.some((p) => p.test(host)));
  return local
    ? "Use a public address: a webhook never reaches this instance's own network."
    : null;
}
