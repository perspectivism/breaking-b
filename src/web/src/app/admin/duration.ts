/** A duration as the API writes it (days.hours:minutes:seconds), in whole hours. */
export function hoursOf(duration: string | undefined): number {
  const match = /^(?:(\d+)\.)?(\d+):(\d+):(\d+)/.exec(duration ?? '');
  if (!match) {
    return 24;
  }
  const [, days = '0', hours, minutes] = match;
  return Number(days) * 24 + Number(hours) + Number(minutes) / 60;
}

/** Whole hours as the API reads a duration. */
export function durationOf(hours: number): string {
  const whole = Math.max(0, Math.round(hours));
  const days = Math.floor(whole / 24);
  const rest = String(whole % 24).padStart(2, '0');
  return days > 0 ? `${String(days)}.${rest}:00:00` : `${rest}:00:00`;
}
