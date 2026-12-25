import { exampleRows } from './csv-example';
import { parseRows } from '../worksheet/rows';

describe('the example of rows to import', () => {
  it('is read whole by Import CSV, with every column kept [WS-05]', () => {
    const text = exampleRows('2026-05-01', false)
      .map((r) => r.join(','))
      .join('\n');
    const { columns, rows, problem } = parseRows(text, '2026-01-01');
    expect(problem).toBeNull();
    expect(columns.every((c) => c.kept)).toBe(true);
    expect(rows.map((r) => r.line?.code)).toEqual(['E0143', 'A4253']);
    expect(rows[1].line?.modifiers).toEqual(['NU', 'KX']);
    expect(rows[1].line?.dateOfService).toBe('2026-05-01');
  });

  it('names the claim of each row for a bulk job [BULK-01]', () => {
    expect(exampleRows('2026-05-01', true)[0][0]).toBe('claim number');
    expect(exampleRows('2026-05-01', true).every((r) => r.length === 7)).toBe(true);
  });
});
