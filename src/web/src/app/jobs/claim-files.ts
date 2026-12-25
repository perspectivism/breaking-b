/** What a file is, read from its header as the server reads it (GS08; docs/bulk-and-edi.md). */
export type FileKind = '835' | '837i' | '837p' | 'other';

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
