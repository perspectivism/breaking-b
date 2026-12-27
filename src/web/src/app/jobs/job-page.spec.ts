import { inputShapes } from '../core/input-shapes';
import { cellProblem } from './job-page';

describe('job review cells', () => {
  it('apply the rules the server applies to an edit, with its messages [BULK-01] [DSN-09]', () => {
    expect(cellProblem('code', 'e0100')).toBeNull();
    expect(cellProblem('code', '')).toBe(inputShapes.code.message);
    expect(cellProblem('modifiers', 'nu rr')).toBeNull();
    expect(cellProblem('modifiers', 'NU RR KX LT RT')).toBe(inputShapes.modifier.message);
    expect(cellProblem('units', '')).toBeNull();
    expect(cellProblem('units', '0')).toBe(inputShapes.units.message);
    expect(cellProblem('zip', '123')).toBe(inputShapes.zip.message);
    expect(cellProblem('state', 'tx')).toBeNull();
    expect(cellProblem('charge', '12.345')).toBe(inputShapes.money.message);
    expect(cellProblem('charge', '$1,090')).toBeNull();
    expect(cellProblem('rentalMonth', '1.5')).toBe(inputShapes.rentalMonth.message);
    expect(cellProblem('patients', '100')).toBe(inputShapes.patients.message);
    expect(cellProblem('ccn', 'abc')).toBe(inputShapes.ccn.message);
  });
});
