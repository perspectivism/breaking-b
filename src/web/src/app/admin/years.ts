import { settingsLimits } from './settings-limits';

/** The earlier years an Admin may choose, and a saved value outside them, so it shows as it is with its error. */
export function yearChoices(saved: number): number[] {
  const choices = Array.from(
    { length: settingsLimits.yearsBack.max - settingsLimits.yearsBack.min + 1 },
    (_, i) => settingsLimits.yearsBack.min + i,
  );
  return choices.includes(saved) ? choices : [...choices, saved];
}

/** The years themselves, which say more than how many there are. */
export function yearsText(years: number, year = new Date().getFullYear()): string {
  const [first, last] = [String(year - years), String(year - 1)];
  return years === 0
    ? 'None'
    : years === 1
      ? last
      : `${first} ${years === 2 ? 'and' : 'to'} ${last}`;
}

/** The first year for which Breaking B reads every kind of service's files; before it, only the three below. */
const allFrom = 2026;

/** Why last year, when it comes (42 CFR 424.44(a)(1)), and what the years chosen leave out. */
export function yearsHint(years: number, year = new Date().getFullYear()): string {
  const why =
    'A claim can be filed up to a year after the service (42 CFR 424.44(a)(1)), so last year’s prices load too, after this year’s. Older years load when someone asks for them.';
  return years > 0 && year - years < allFrom
    ? `${why} Before ${String(allFrom)}, only ambulance, equipment and supplies, and Part B drugs have prices here.`
    : why;
}
