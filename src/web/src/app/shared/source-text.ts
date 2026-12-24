import type { Schemas } from '../api/api';

type Source = Schemas['SourceBody'];

/** A dataset's release, with the dates of service it is effective for (EXP-03, EXP-09). */
export function releaseText(
  title: string | null | undefined,
  dataset: string | null | undefined,
  release: string | null | undefined,
  effective: Schemas['DateRangeBody'] | null | undefined,
): string {
  return [
    title ?? `CMS ${dataset ?? 'data'}`,
    release,
    effective && `effective ${effective.from} to ${effective.to}`,
  ]
    .filter(Boolean)
    .join(', ');
}

/** Where a value came from, in a few words, for its badge and its screen-reader description (EXP-09, EXP-10). */
export function sourceText(
  source: Source | null | undefined,
  step?: (n: number) => string,
): string {
  if (!source) {
    return 'No source recorded';
  }
  switch (source.kind) {
    case 'file':
      return [
        releaseText(source.title, source.dataset, source.release, source.effective),
        source.file && (source.row ? `${source.file} row ${String(source.row)}` : source.file),
      ]
        .filter(Boolean)
        .join(', ');
    case 'input':
      return `Your entry: ${source.input ?? ''}`;
    case 'step':
      return step ? step(Number(source.step)) : `Step ${String(source.step ?? '')}`;
    case 'policy':
      return source.title ?? source.name ?? 'Policy';
    case 'rule':
      return `Stated by the rule ${source.name ?? ''}`;
    case 'supplied':
      return 'Your supplied rate';
    default:
      return source.kind;
  }
}
