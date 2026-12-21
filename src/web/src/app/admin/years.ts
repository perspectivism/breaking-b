import { settingsLimits } from './settings-limits';

/** The earlier years an Admin may choose, and a saved value outside them, so it shows as it is with its error. */
export function yearChoices(saved: number): number[] {
  const choices = Array.from(
    { length: settingsLimits.yearsBack.max - settingsLimits.yearsBack.min + 1 },
    (_, i) => settingsLimits.yearsBack.min + i,
  );
  return choices.includes(saved) ? choices : [...choices, saved];
}

export function yearsText(years: number): string {
  return years === 0 ? 'None' : years === 1 ? '1 year' : `${String(years)} years`;
}

/** Why the choice stops at the limit (42 CFR 424.44(a)(1)). */
export const yearsHint =
  'Claims are filed within a year of the date of service (42 CFR 424.44(a)(1)). Older years load when someone asks for them.';
