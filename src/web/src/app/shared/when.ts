const format = (timeZone?: string): Intl.DateTimeFormat =>
  new Intl.DateTimeFormat('en-US', {
    year: 'numeric',
    month: 'short',
    day: 'numeric',
    hour: 'numeric',
    minute: '2-digit',
    timeZone,
    timeZoneName: 'short',
  });

const local = format();

/**
 * A moment the API gives as an ISO 8601 timestamp, written for people in the browser's time zone, such as
 * "Dec 9, 2026, 2:05 PM UTC". Missing or unreadable values give an empty string.
 */
export function when(iso: string | null | undefined, timeZone?: string): string {
  if (iso === null || iso === undefined || iso === '') return '';
  const moment = new Date(iso);
  if (Number.isNaN(moment.getTime())) return '';
  return (timeZone === undefined ? local : format(timeZone)).format(moment);
}

/** The next 00:00 Coordinated Universal Time (UTC) after a moment, when the AI usage day resets (ADM-11). */
export function nextUtcDay(now: Date): string {
  return new Date(
    Date.UTC(now.getUTCFullYear(), now.getUTCMonth(), now.getUTCDate() + 1),
  ).toISOString();
}

/** The latest day that is today somewhere on Earth, at UTC+14, as YYYY-MM-DD (FutureCutoffException.Latest). */
export function latestToday(now = new Date()): string {
  return utcToday(new Date(now.getTime() + 14 * 3_600_000));
}

/** Today in Coordinated Universal Time (UTC), as YYYY-MM-DD: the day the server checks dates against. */
export function utcToday(now = new Date()): string {
  return now.toISOString().slice(0, 10);
}
