import {
  distinctNames,
  droppedFiles,
  fileKind,
  namedProblem,
  performanceYears,
  sameBytes,
} from './claim-files';

const header = (version: string) => `ISA*00*~GS*HC*A*B*20261210*1200*1*X*${version}~`;

describe('claim files', () => {
  it('names the performance year for services of last year and this one [ADJ-10]', () => {
    expect(performanceYears(2026)).toBe('2024 for 2026');
    expect(performanceYears(2027)).toBe('2024 for 2026, 2025 for 2027');
    expect(performanceYears(2028)).toBe('2025 for 2027, 2026 for 2028');
  });

  it('takes the files let go on a box and names a folder among them [BULK-01]', () => {
    const item = (name: string, isDirectory: boolean) => ({
      kind: 'file',
      webkitGetAsEntry: () => ({ name, isDirectory }),
    });
    const drop = (...names: [string, boolean][]) =>
      droppedFiles({
        items: names.map(([name, folder]) => item(name, folder)),
        files: names.map(([name]) => new File(['x'], name)),
      } as unknown as DataTransfer);
    expect(drop(['a.csv', false])).toMatchObject({ files: [{ name: 'a.csv' }], folders: null });
    const mixed = drop(['march', true], ['a.csv', false]);
    expect(mixed.files.map((f) => f.name)).toEqual(['a.csv']);
    expect(mixed.folders).toBe('march is a folder. Open it and add the files in it.');
    expect(drop(['march', true], ['april', true]).folders).toBe(
      'march and april are folders. Open them and add the files in them.',
    );
    expect(droppedFiles(null)).toEqual({ files: [], folders: null });
  });

  it('of one name are told apart by a number [RCN-01]', () => {
    expect(distinctNames(['a.837', 'b.837', 'a.837', 'a.837'])).toEqual([
      'a.837',
      'b.837',
      'a.837 (2)',
      'a.837 (3)',
    ]);
  });

  it('are told apart by their header, not their name [RCN-01]', async () => {
    expect(await fileKind(new Blob([header('005010X222A1')]))).toBe('837p');
    expect(await fileKind(new Blob([header('005010X223A2')]))).toBe('837i');
    expect(await fileKind(new Blob([header('005010X221A1')]))).toBe('835');
    expect(await fileKind(new Blob([`\uFEFF${header('005010X222A1')}`]))).toBe('837p');
    expect(await fileKind(new Blob([`\r\n  ${header('005010X223A2')}`]))).toBe('837i');
    expect(await fileKind(new Blob([header('005010X279A1')]))).toBe('other');
    expect(await fileKind(new Blob(['claim,code\n005010X222A1,E0100\n']))).toBe('other');
    expect(await fileKind(new Blob([]))).toBe('other');
  });

  it('added twice are found by their bytes [RCN-01]', async () => {
    expect(await sameBytes(new Blob(['same']), new Blob(['sa', 'me']))).toBe(true);
    expect(await sameBytes(new Blob(['same']), new Blob(['sane']))).toBe(false);
    expect(await sameBytes(new Blob(['same']), new Blob(['same ']))).toBe(false);
  });

  it('are named by a refusal, which numbers all but the first [DSN-09]', () => {
    const names = ['monday.837', 'tuesday.837'];
    expect(namedProblem('File 2: The file ends early.', names)).toBe(
      'tuesday.837: The file ends early.',
    );
    expect(namedProblem('The file holds no claims.', names)).toBe(
      'monday.837: The file holds no claims.',
    );
    expect(namedProblem('File 9: Odd.', names)).toBe('File 9: Odd.');
    const together = 'The files together have more than 50000 claims.';
    expect(namedProblem(together, names)).toBe(together);
  });
});
