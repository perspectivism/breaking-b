import type { Schemas } from '../api/api';

type AdminStatus = Schemas['AdminStatus'];

/** What a closed row of the Status page says: its answer, and any problem, which stays in view (ADM-06). */
export interface Answer {
  readonly text: string;
  readonly problem?: string;
}

/** What the rows about data say in the moments after the server starts, before it has read what it prices with. */
export const starting =
  'Breaking B just started and is still reading its data. This page updates when it is ready.';

/** How many of Medicare's price lists can price a day, naming the few that cannot. */
export function pricingAnswer(
  status: AdminStatus,
  day: string,
  name: (system: string) => string,
): Answer {
  if (!status.dataRead) {
    return { text: starting };
  }
  const all = status.availablePricingDates;
  const without = all.filter((p) => !p.spans.some((s) => s.from <= day && day <= s.to));
  if (without.length === 0) {
    return { text: `All ${String(all.length)} Medicare price lists have prices for today.` };
  }
  const priced = all.length - without.length;
  const text = `${String(priced)} of ${String(all.length)} Medicare price lists ${priced === 1 ? 'has' : 'have'} prices for today.`;
  return {
    text:
      without.length <= 3
        ? `${text} Not yet: ${without.map((p) => name(p.system)).join(', ')}.`
        : text,
  };
}

/** Releases in use that changed far more than usual, until an Admin dismisses the note: a smaller change is noted nowhere here. */
export function muchChanged(status: AdminStatus): readonly Schemas['ReleaseFinding'][] {
  return status.findings.filter((f) => f.waitsForDecision);
}

/** What a dataset has on hold: its one file by name, or how many. */
export function heldText(status: AdminStatus, dataset: string): string | null {
  const held = status.onHold.filter((h) => h.dataset === dataset);
  return held.length === 0
    ? null
    : held.length === 1
      ? `${held[0].waitsForLicense ? 'Waiting for a license' : 'On hold'}: ${held[0].release}`
      : `${String(held.length)} files on hold`;
}

/** How many sets of files are in use, and what is wrong with any. */
export function filesAnswer(status: AdminStatus): Answer {
  if (!status.dataRead) {
    return { text: starting };
  }
  const items = status.datasets.items;
  const used = items.filter((d) => d.releases.length > 0).length;
  const license = status.onHold.filter((h) => h.waitsForLicense).length;
  const held = status.onHold.length - license;
  const problem = [
    held > 0 && `${String(held)} on hold`,
    license > 0 && `${String(license)} waiting for a license`,
  ]
    .filter((p) => p !== false)
    .join(', ');
  return {
    text:
      items.length === 0
        ? 'None are in use yet.'
        : `${String(used)} of ${String(items.length)} sets of files are in use.`,
    ...(problem && { problem }),
  };
}

/** Whether AI is on and connected. */
export function aiAnswer(ai: AdminStatus['ai']): Answer {
  if (!ai.enabled) {
    return {
      text: ai.connected ? 'Off. Ready to turn on.' : 'Off. Pricing and search work without it.',
    };
  }
  const text = `On; web lookup ${ai.webLookup ? 'on' : 'off'}.`;
  if (!ai.connected) {
    return { text, problem: 'No Foundry resource is connected' };
  }
  return ai.signedIn.state === 'signedOut' || ai.signedIn.state === 'differs'
    ? { text, problem: 'Sign in to Foundry again' }
    : { text };
}

/** Sets of files with a problem first, then by title, so what needs a look is not at the end of a long table. */
export function problemsFirst(status: AdminStatus): readonly Schemas['DatasetItem'][] {
  const problem = (d: Schemas['DatasetItem']) =>
    status.onHold.some((h) => h.dataset === d.dataset) ||
    muchChanged(status).some((f) => f.dataset === d.dataset)
      ? 0
      : 1;
  return [...status.datasets.items].sort(
    (a, b) => problem(a) - problem(b) || a.title.localeCompare(b.title, 'en'),
  );
}
