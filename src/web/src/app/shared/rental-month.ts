/** The month modifiers: KH marks the first month of a rental, KI the second or third, KJ the rest. */
const marks: Readonly<Record<string, readonly [first: number, last: number]>> = {
  KH: [1, 1],
  KI: [2, 3],
  KJ: [4, Infinity],
};

/** A choice of rental month, by the first month it covers, which stands for them all: they pay the same. */
export interface RentalChoice {
  readonly from: string;
  readonly name: string;
}

const capped: readonly RentalChoice[] = [
  { from: '1', name: 'Months 1 to 3' },
  { from: '4', name: 'Months 4 to 13' },
  { from: '14', name: 'After month 13' },
];

/** A nerve stimulator is rented for two months at most. */
const stimulator: readonly RentalChoice[] = [
  { from: '1', name: 'Month 1' },
  { from: '2', name: 'Month 2' },
  { from: '3', name: 'After month 2' },
];

/** How to ask which month of a rental a line is for. */
export interface RentalMonth {
  readonly choices: readonly RentalChoice[];
  /** The choice that covers the month entered, or null. */
  readonly chosen: string | null;
  /** The month as a modifier gives it, which leaves nothing to ask: "2 or 3, from modifier KI". */
  readonly said: string | null;
  /** What to do where the month entered is not one the modifier marks. */
  readonly conflict: string | null;
}

/** Asks for a line's rental month, unless one of its modifiers gives it. The rule is the one that asks for the month. */
export function rentalMonth(
  month: string,
  modifiers: readonly string[],
  rule?: string | null,
): RentalMonth {
  const twoMonths = rule === 'dmepos.tens-rental';
  const choices = twoMonths ? stimulator : capped;
  const entered = month.trim() === '' ? null : Number(month);
  const chosen =
    choices.filter((c) => entered !== null && Number(c.from) <= entered).at(-1) ?? null;
  const marked = [...new Set(modifiers.map((m) => m.trim().toUpperCase()))].filter(
    (m) => m in marks,
  );
  const open = { choices, chosen: chosen?.from ?? null, said: null, conflict: null };
  // Two month modifiers contradict each other, which the estimate says.
  if (marked.length !== 1) {
    return open;
  }

  const [first, last] = marks[marked[0]];
  const words = first === last ? '1' : last === 3 ? '2 or 3' : twoMonths ? '4 or later' : '4 to 13';
  // Months 1 to 3 of a capped rental pay the same, so either modifier agrees with them.
  const [least, most] = !twoMonths && last <= 3 ? [1, 3] : [first, last];
  if (entered !== null && (entered < least || entered > most)) {
    return {
      ...open,
      conflict: `${marked[0]} means month ${words}. Change the rental month or the modifier.`,
    };
  }

  // KI leaves open whether a nerve stimulator is in its second month, which is paid, or its third. A month past the
  // last paid says more than KJ.
  const unsaid = twoMonths ? marked[0] === 'KI' : (entered ?? 0) > 13;
  return unsaid ? open : { ...open, said: `${words}, from modifier ${marked[0]}` };
}
