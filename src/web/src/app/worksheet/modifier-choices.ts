// The sets of modifiers a published amount depends on, as the required inputs list them: "NU", or "KF NU" for two modifiers
// entered together (RES-04, MOD-02).
import { orList } from './edit-words';

const setsOf = (choices: readonly string[]): string[][] =>
  choices.map((c) => c.split(' ').filter((m) => m !== '')).filter((s) => s.length > 0);

/** Each modifier once, in the order written: one entered twice changes nothing Medicare pays. */
export function distinctModifiers(modifiers: readonly string[]): string[] {
  return [...new Set(modifiers)];
}

/**
 * The fewest modifiers that complete a set, each way: NU, RR or UE where KE NU has a rate of its own too. Empty when the
 * line has a whole set, or modifiers no set has together.
 */
export function modifiersToAdd(
  choices: readonly string[],
  entered: readonly string[],
): readonly (readonly string[])[] {
  const sets = setsOf(choices);
  const own = entered.filter((m) => sets.some((s) => s.includes(m)));
  const left = sets
    .filter((s) => own.every((m) => s.includes(m)))
    .map((s) => s.filter((m) => !own.includes(m)));
  return left.some((s) => s.length === 0)
    ? []
    : left.filter((s) => !left.some((o) => o.length < s.length && o.every((m) => s.includes(m))));
}

/** "NU, RR or UE", or "KF with NU, RR or UE" where every way needs KF. */
export function modifierWords(ways: readonly (readonly string[])[]): string {
  const shared = ways.length < 2 ? [] : ways[0].filter((m) => ways.every((w) => w.includes(m)));
  const either = orList(ways.map((w) => w.filter((m) => !shared.includes(m)).join(' and ')));
  return shared.length === 0 ? either : `${shared.join(' and ')} with ${either}`;
}

/** The modifiers to list first for a code: the fewest that give a rate of their own. */
export function recommendedModifiers(choices: readonly string[]): string[] {
  return distinctModifiers(modifiersToAdd(choices, []).flat());
}

/** The rest of the modifiers that have a rate of their own, such as KE beside NU, RR and UE. */
export function otherModifiers(choices: readonly string[]): string[] {
  const first = recommendedModifiers(choices);
  return distinctModifiers(setsOf(choices).flat()).filter((m) => !first.includes(m));
}
