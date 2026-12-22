/** A duration as the API writes it (days.hours:minutes:seconds), in hours. */
export function hoursOf(duration: string | undefined): number {
  const match = /^(?:(\d+)\.)?(\d+):(\d+):(\d+)/.exec(duration ?? '');
  if (!match) {
    return 24;
  }
  const [, days = '0', hours, minutes] = match;
  return Number(days) * 24 + Number(hours) + Number(minutes) / 60;
}

/** Hours, perhaps with a fraction, as the API reads a duration, to the minute. */
export function durationOf(hours: number): string {
  const minutes = Math.max(0, Math.round(hours * 60));
  const days = Math.floor(minutes / 1440);
  const pad = (n: number) => String(n).padStart(2, '0');
  const time = `${pad(Math.floor(minutes / 60) % 24)}:${pad(minutes % 60)}:00`;
  return days > 0 ? `${String(days)}.${time}` : time;
}
