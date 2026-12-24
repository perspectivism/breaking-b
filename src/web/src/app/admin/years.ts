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

/** What the choice loads, why last year is enough for most (42 CFR 424.44(a)(1)), and what has no prices that far back. */
export function yearsHint(years: number, year = new Date().getFullYear()): string {
  const filing = 'a claim can be filed up to a year after the service (42 CFR 424.44(a)(1))';
  const last = String(year - 1);
  const loads =
    years === 0
      ? `Prices load from ${String(year)} on. To price last year’s claims too, choose ${last}: ${filing}.`
      : years === 1
        ? `Prices for ${last} load after this year’s, because ${filing}.`
        : `Prices for ${yearsText(years, year)} load after this year’s. Most people need only ${last}: ${filing}.`;
  return years > 0 && year - years < allFrom
    ? `${loads} Before ${String(allFrom)}, only ambulance, equipment and supplies, and Part B drugs have prices here.`
    : loads;
}
