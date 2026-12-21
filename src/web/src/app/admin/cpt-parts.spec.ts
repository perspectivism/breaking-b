import { headerProblem, uploadHeader } from './cpt-parts';

describe('description upload', () => {
  it('takes the first line the server takes, and says what it must be otherwise [CPT-03] [DSN-09]', () => {
    const message = 'The first line must be code,type,description.';
    expect(headerProblem(null)).toBeNull();
    expect(headerProblem(uploadHeader)).toBeNull();
    expect(headerProblem('\uFEFFcode,type,description')).toBeNull();
    expect(headerProblem('"code","type","description"')).toBeNull();
    expect(headerProblem('code,description,type')).toBe(message);
    expect(headerProblem('Code,Type,Description')).toBe(message);
    expect(headerProblem('')).toBe(message);
  });
});
