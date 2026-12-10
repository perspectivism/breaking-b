import type { Schemas } from '../api/api';

type Span = Schemas['DateSpan'];

/** Date spans as people read them: "2026-01-01 to 2026-03-31, 2026-07-01". */
export function spansText(spans: readonly Span[]): string {
  return spans.length === 0
    ? 'None'
    : spans.map((s) => (s.from === s.to ? s.from : `${s.from} to ${s.to}`)).join(', ');
}

/** The days between spans, which cannot be priced; spans come in order and never overlap. */
export function gaps(spans: readonly Span[]): Span[] {
  const between: Span[] = [];
  for (let i = 1; i < spans.length; i++) {
    const from = shift(spans[i - 1].to, 1);
    const to = shift(spans[i].from, -1);
    if (from <= to) between.push({ from, to });
  }
  return between;
}

function shift(day: string, by: number): string {
  const date = new Date(`${day}T00:00:00Z`);
  date.setUTCDate(date.getUTCDate() + by);
  return date.toISOString().slice(0, 10);
}
