import { DOCUMENT, inject } from '@angular/core';

/** What a file is, read from its header as the server reads it (GS08; docs/bulk-and-edi.md). */
export type FileKind = '835' | '837i' | '837p' | 'other';

/**
 * What each file chooser offers first, by the names claim and payment files usually have. No media types: a browser takes
 * text/plain for any kind of text file. A file with another name can still be dropped, or chosen under all files, and is
 * then read by what is in it.
 */
const anyEdi = '.txt,.dat,.edi,.x12';
export const claimNames = `.837,.837p,.837i,.clm,${anyEdi}`;
export const paymentNames = `.835,.era,${anyEdi}`;
export const batchNames = `.csv,${claimNames}`;

/**
 * The names a file chooser offers. A computer's has a choice of all files beside them; a phone's or a tablet's has none and
 * grays out the rest, so there it offers every file.
 */
export function offered(names: string): string | null {
  const view = inject(DOCUMENT).defaultView;
  return view && 'matchMedia' in view && view.matchMedia('(pointer: coarse)').matches
    ? null
    : names;
}

/** Whether what is dragged is files: a box for files never takes text or a link, nor looks as if it would. */
export function carriesFiles(event: DragEvent): boolean {
  return event.dataTransfer?.types.includes('Files') ?? false;
}

/** Whether what is dragged left the box: moving over something in it is still over it. */
export function leftBox(event: DragEvent): boolean {
  const box = event.currentTarget as Element;
  return !(event.relatedTarget instanceof Node && box.contains(event.relatedTarget));
}

/** The files let go on a box, and what to say of a folder among them: the browser gives it as a file that cannot be read. */
export function droppedFiles(data: Pick<DataTransfer, 'items' | 'files'> | null): {
  readonly files: File[];
  readonly folders: string | null;
} {
  const items = Array.from(data?.items ?? []).filter((i) => i.kind === 'file');
  const folders = items.flatMap((i) => {
    const entry = i.webkitGetAsEntry();
    return entry?.isDirectory ? [entry.name] : [];
  });
  const files = Array.from(data?.files ?? []).filter((f) => !folders.includes(f.name));
  return {
    files,
    folders:
      folders.length === 0
        ? null
        : folders.length === 1
          ? `${folders[0]} is a folder. Open it and add the files in it.`
          : `${folders.join(' and ')} are folders. Open them and add the files in them.`,
  };
}

export async function fileKind(file: Blob): Promise<FileKind> {
  const start = await file.slice(0, 4096).text();
  if (!start.replace(/^\uFEFF/, '').startsWith('ISA')) {
    return 'other';
  }
  if (start.includes('005010X221')) {
    return '835';
  }
  if (start.includes('005010X222')) {
    return '837p';
  }
  return start.includes('005010X223') ? '837i' : 'other';
}

/** Whether two files hold the same bytes, so one chosen twice is added once. */
export async function sameBytes(one: Blob, other: Blob): Promise<boolean> {
  if (one.size !== other.size) {
    return false;
  }
  const step = 4_000_000;
  for (let at = 0; at < one.size; at += step) {
    const [a, b] = await Promise.all(
      [one, other].map(async (f) => new Uint8Array(await f.slice(at, at + step).arrayBuffer())),
    );
    if (a.some((byte, i) => byte !== b[i])) {
      return false;
    }
  }
  return true;
}

/** Each file's name, those after the first of the same name with a number, so files of one name are told apart. */
export function distinctNames(names: readonly string[]): string[] {
  return names.map((name, i) => {
    const before = names.slice(0, i).filter((n) => n === name).length;
    return before === 0 ? name : `${name} (${String(before + 1)})`;
  });
}

/**
 * Why the server refused claim files sent together, by the name of the file at fault: it names the second and later by
 * number, told from the sizes sent with them (ProfessionalClaims.ReadAsync), and the first not at all. Too much in all of them together is no one file's fault.
 */
export function namedProblem(detail: string, names: readonly string[]): string {
  if (detail.startsWith('The files together ')) {
    return detail;
  }
  const numbered = /^File (\d+): (.+)$/s.exec(detail);
  const name = names.at(numbered ? Number(numbered[1]) - 1 : 0);
  return name === undefined ? detail : `${name}: ${numbered?.[2] ?? detail}`;
}

/** The answers to whether a job's clinicians are qualifying APM participants (ADJ-10), as the server takes them. */
export const qualifyingChoices = [
  { value: '', name: 'Not known' },
  { value: 'qp', name: 'Yes, all of them' },
  { value: 'notQp', name: 'No, none of them' },
] as const;

/**
 * The performance year to look up for services of last year and this one, two years before each (ADJ-10): claims of last
 * year are still being paid. The higher rate starts with 2026.
 */
export function performanceYears(year = new Date().getFullYear()): string {
  return [year - 1, year]
    .filter((service) => service >= 2026)
    .map((service) => `${String(service - 2)} for ${String(service)}`)
    .join(', ');
}
