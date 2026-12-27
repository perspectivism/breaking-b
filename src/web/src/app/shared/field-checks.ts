import { signal } from '@angular/core';
import { afterPress } from './after-press';
import { afterLayout, bringIntoView } from './bring-into-view';
import type { Limit } from '../admin/settings-limits';
import { latestToday, utcToday } from './when';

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

/**
 * The first year the server takes for an uploaded CPT edition (CptActions.FirstEditionYear; BrowserLimitsTests): the
 * 1970 edition was the first with the five-character codes the upload reads; 1966's had four digits.
 */
export const firstEditionYear = 1970;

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
  const today = utcToday(now);
  return text !== '' && text < today
    ? `The license end date has passed. Licenses count days in Coordinated Universal Time (UTC), where today is ${today}.`
    : null;
}

/** The server's publication cutoff check (ReconciliationEndpoints): a day that is today somewhere, or earlier. */
export function cutoffProblem(text: string, now = new Date()): string | null {
  if (text === '') {
    return 'Enter a day.';
  }
  return text > latestToday(now)
    ? "Use today or an earlier day: data published after today doesn't exist yet."
    : null;
}

/** The server's limit on a bulk upload or an attached 835 file (UploadLimits.MostBytes; BrowserLimitsTests). */
export const jobMostBytes = 100_000_000;

/** The server's limit on 835 files a job takes (ReconciliationStore.MostFiles; BrowserLimitsTests). */
export const mostPayments = 10;

/** The server's limit on an uploaded CPT description file (UploadFormat.MostBytes; BrowserLimitsTests). */
export const descriptionsMostBytes = 50_000_000;

/** An upload over the server's limit, found before any of it is sent; null when it fits. */
export function sizeProblem(file: Blob, mostBytes: number, message: string): string | null {
  return file.size === 0
    ? 'This file is empty. Export it again, then choose it.'
    : file.size > mostBytes
      ? message
      : null;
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
    afterPress(() => {
      this.show(id, this.check(id));
    });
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
      // After the errors render, so a screen reader reads the field with its error, and after a row that opened for it.
      const first = wrong[0][0];
      afterLayout(() => {
        bringIntoView(document.getElementById(first));
      });
    }
    return wrong.length === 0;
  }

  /**
   * Shows the errors of saved values a limit now refuses, once the fields are drawn, and forgets those of values that
   * were replaced; the values are never changed.
   */
  reveal(ids: readonly string[]): void {
    setTimeout(() => {
      for (const id of ids) {
        this.show(id, this.check(id));
      }
    });
  }

  /** Whether any of these fields shows an error. */
  any(ids: readonly string[]): boolean {
    return ids.some((id) => this.error(id) !== null);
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

/**
 * The IPv4 networks that never reach the public internet, as the server lists them (PublicAddress.NotPublic): first
 * three octets and prefix length, written as numbers so no line reads as an address.
 */
const notPublicIpv4: readonly (readonly [number, number, number, number])[] = [
  [0, 0, 0, 8],
  [10, 0, 0, 8],
  [100, 64, 0, 10],
  [127, 0, 0, 8],
  [169, 254, 0, 16],
  [172, 16, 0, 12],
  [192, 0, 0, 24],
  [192, 0, 2, 24],
  [192, 88, 99, 24],
  [192, 168, 0, 16],
  [198, 18, 0, 15],
  [198, 51, 100, 24],
  [203, 0, 113, 24],
  [224, 0, 0, 4],
  [240, 0, 0, 4],
];

/** Whether an IPv4 address, as four octets, is in none of the networks above. */
function publicIpv4(octets: readonly number[]): boolean {
  const value = (bytes: readonly number[]) => bytes.reduce((n, b) => n * 256 + b, 0);
  const address = value(octets);
  return !notPublicIpv4.some(([x, y, z, bits]) => {
    const size = 2 ** (32 - bits);
    return Math.floor(address / size) === Math.floor(value([x, y, z, 0]) / size);
  });
}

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
  if (host.startsWith('[')) {
    return 'Use a host name or an IPv4 address.';
  }
  const local =
    host === 'localhost' ||
    !host.includes('.') ||
    (/^\d{1,3}(\.\d{1,3}){3}$/.test(host) && !publicIpv4(host.split('.').map(Number)));
  return local
    ? "Use a public address: a webhook never reaches this instance's own network."
    : null;
}
