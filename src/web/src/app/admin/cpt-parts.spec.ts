import { headerProblem, uploadHeader } from './cpt-parts';

describe('description upload', () => {
  it('takes the first line the server takes, and says what it must be otherwise [CPT-03] [DSN-09]', () => {
    const message = 'The first line must be code,type,description.';
    const bytes = (text: string) => new TextEncoder().encode(text);
    expect(headerProblem(null)).toBeNull();
    expect(headerProblem(bytes(uploadHeader))).toBeNull();
    expect(headerProblem(bytes('\uFEFFcode,type,description\r\nA0428,short,x'))).toBeNull();
    expect(headerProblem(bytes('"code","type","description"'))).toBeNull();
    // Blank lines before it are skipped, and a line may end in CR alone, as the server reads them.
    expect(headerProblem(bytes('\r\n\ncode,type,description\rA0428,short,x'))).toBeNull();
    // A character cut in two at the end of the bytes read is no error; a byte UTF-8 never has is.
    expect(headerProblem(bytes('code,type,description\né').slice(0, -1))).toBeNull();
    expect(headerProblem(new Uint8Array([0xff, 0xfe, 0x63, 0x00]))).toBe(
      'The file is not UTF-8 text.',
    );
    expect(headerProblem(bytes('code,description,type'))).toBe(message);
    expect(headerProblem(bytes('Code,Type,Description'))).toBe(message);
    expect(headerProblem(bytes(''))).toBe(message);
  });
});
