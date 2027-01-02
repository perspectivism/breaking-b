import Papa from 'papaparse';
import type { Schemas } from '../api/api';
import { columnSummary, exportCsv, isoDate, letter, mostCharacters, parseRows } from './rows';

// Codes are HCPCS Level II; amounts and ZIP codes are made up (labeled synthetic): no CMS value is asserted here.
const date = '2026-05-01';

describe('letter', () => {
  it('names columns as a spreadsheet does', () => {
    expect([1, 2, 26, 27, 52, 703].map(letter)).toEqual(['A', 'B', 'Z', 'AA', 'AZ', 'AAA']);
  });
});

describe('isoDate', () => {
  it('reads both date forms and refuses a day that does not exist', () => {
    expect(isoDate('2026-05-01')).toBe('2026-05-01');
    expect(isoDate('5/1/2026')).toBe('2026-05-01');
    expect(isoDate('2026-02-30')).toBeNull();
    expect(isoDate('13/1/2026')).toBeNull();
    expect(isoDate('May 1')).toBeNull();
  });
});

describe('parseRows [WS-05]', () => {
  it('keeps pricing columns as text and drops the rest', () => {
    const parsed = parseRows(
      'Patient\tHCPCS\tMod\tUnits\tZIP\tCharge\nA. Person\te0100\tnu\t1\t01234\t$1,250.00\n',
      date,
    );
    expect(parsed.problem).toBeNull();
    expect(columnSummary(parsed.columns)).toEqual({
      kept: ['code', 'modifiers', 'units', 'ZIP code', 'charge'],
      dropped: ['Patient'],
    });
    const [row] = parsed.rows;
    expect(row.number).toBe(2);
    expect(row.cells.map((c) => c.letter)).toEqual(['B', 'C', 'D', 'E', 'F']);
    expect(row.cells.some((c) => c.text === 'A. Person')).toBe(false);
    expect(row.line).toMatchObject({
      code: 'E0100',
      modifiers: ['NU'],
      units: '1',
      zip: '01234',
      charge: '1250.00',
      dateOfService: date,
    });
    // They are what a person could type, so they count as typed (ADR 0091).
    expect(row.line?.uploadMarked).toEqual([]);
  });

  it('reads a CSV file with quotes, a byte-order mark and several modifier columns', () => {
    const parsed = parseRows(
      '﻿code,modifier 1,modifier 2,date of service,note\r\n"E0100",RT,LT,6/2/2026,"a, b"\r\n',
      date,
    );
    expect(parsed.rows[0].line).toMatchObject({
      code: 'E0100',
      modifiers: ['RT', 'LT'],
      dateOfService: '2026-06-02',
    });
    expect(columnSummary(parsed.columns).dropped).toEqual(['note']);
  });

  it('shows each bad cell with its column and adds no line for that row', () => {
    const parsed = parseRows('code,units,zip,date\nE01,0,1234,2026-02-30\nE0100,,,\n', date);
    const [bad, good] = parsed.rows;
    expect(bad.line).toBeNull();
    expect(bad.cells.filter((c) => c.error).map((c) => c.letter)).toEqual(['A', 'B', 'C', 'D']);
    expect(good.line?.code).toBe('E0100');
  });

  it('marks only a date taken from a claim opened from an uploaded file', () => {
    const rows = parseRows('code,date\nE0100,\nE0100,5/2/2026\n', date, true).rows;
    expect(rows.map((r) => r.line?.uploadMarked)).toEqual([['dateOfService'], []]);
  });

  it('takes a modifier written twice once', () => {
    const [row] = parseRows('code,modifiers\nE0100,RT LT NU KX NU\n', date).rows;
    expect(row.line?.modifiers).toEqual(['RT', 'LT', 'NU', 'KX']);
  });

  it('requires a code in each row and at most four modifiers', () => {
    const parsed = parseRows('code,modifiers\n,NU\nE0100,RT LT NU KX TC\n', date);
    expect(parsed.rows.map((r) => r.line)).toEqual([null, null]);
    expect(parsed.rows[0].cells[0].error).not.toBeNull();
    expect(parsed.rows[1].cells[1].error).not.toBeNull();
  });

  it('explains what is missing instead of guessing', () => {
    expect(parseRows('', date).problem).toBe('There is nothing to add.');
    expect(parseRows('units,zip\n1,01234\n', date).problem).toContain('No code column');
    for (const name of ['CPT', 'CPT/HCPCS', 'HCPCS/CPT Code', 'Procedure', 'Proc Code']) {
      expect(parseRows(`${name},units\nE0100,1\n`, date).problem).toBeNull();
    }
    expect(parseRows('code\n', date).problem).toBe('There are no rows under the column names.');
    expect(parseRows('x'.repeat(mostCharacters + 1), date).problem).toContain('too much');
  });
});

describe('exportCsv [WS-05] [BULK-07] [CODE-06] [PS-04] [ENG-12] [ENG-13]', () => {
  // A minimal priced line; only the fields the export reads are set.
  const line = {
    id: '1',
    input: { id: '1', code: 'E0100', modifiers: ['NU'], units: 1, location: { zip: '01234' } },
    coverage: {
      label: 'Synthetic label',
      text: 'CMS coverage indicator: Synthetic label.',
      source: { kind: 'file', title: 'Synthetic codes', release: 'R1', file: 'c.txt', row: 3 },
    },
    attention: [],
    dateBasis: { text: 'Calculated for the requested date' },
    estimates: [
      {
        paymentSystem: 'dmepos',
        amounts: {
          allowed: { status: 'available', value: '100.00', beforeEdits: [] },
          medicarePayment: {
            status: 'scenarios',
            scenarios: [
              { deductible: 'met', value: '78.40' },
              { deductible: 'notMet', value: '0.00' },
            ],
            beforeEdits: [],
          },
          patientResponsibility: {
            status: 'unavailable',
            reason: { text: 'Not established' },
            beforeEdits: [],
          },
        },
        attention: [{ text: 'Check the rental month' }],
        facts: {
          dateBasis: { text: 'Calculated for the requested date' },
          defaults: [{ reason: 'no_cost_sharing', text: 'The patient pays nothing.' }],
        },
      },
    ],
  } as unknown as Schemas['LineBodyResult'];

  it('writes inputs, amounts, blanks for unavailable amounts and the label', () => {
    const text = exportCsv(
      { lines: [line], note: 'Estimate only.' },
      () => '=cane',
      'Last priced estimate',
    );
    expect(text.endsWith('\r\n')).toBe(true);
    const [header, row] = Papa.parse<string[]>(text, { skipEmptyLines: true }).data;
    const cell = (name: string) => row[header.indexOf(name)];
    expect(cell('code')).toBe('E0100');
    expect(cell('zip')).toBe('01234');
    expect(cell('allowed_amount')).toBe('100.00');
    expect(cell('medicare_payment')).toBe('');
    expect(cell('medicare_payment_deductible_met')).toBe('78.40');
    expect(cell('medicare_payment_deductible_not_met')).toBe('0.00');
    expect(cell('patient_responsibility')).toBe('');
    expect(cell('cost_sharing')).toBe('The patient pays nothing.');
    expect(cell('unavailable')).toBe('Estimated patient responsibility: Not established');
    expect(cell('attention')).toBe('Check the rental month');
    expect(cell('label')).toBe('Last priced estimate');
    expect(cell('note')).toBe('Estimate only.');
    expect(cell('coverage')).toBe('CMS coverage indicator: Synthetic label.');
    expect(cell('coverage_source')).toBe('Synthetic codes, R1, c.txt row 3');
    // A spreadsheet must not run a description as a formula.
    expect(cell('description')).toBe("'=cane");
  });

  it('marks a not-covered line with no estimate in the attention column', () => {
    const unpriced = {
      ...line,
      coverage: { ...line.coverage, notCovered: true },
      attention: [{ text: 'Synthetic attention item' }],
      unavailable: { text: 'No fee schedule lists the code.' },
      estimates: [],
    } as unknown as Schemas['LineBodyResult'];
    const [header, row] = Papa.parse<string[]>(
      exportCsv({ lines: [unpriced], note: '' }, () => '', ''),
      {
        skipEmptyLines: true,
      },
    ).data;
    expect(row[header.indexOf('attention')]).toBe('Not covered. Synthetic attention item');
    expect(row[header.indexOf('unavailable')]).toBe('No fee schedule lists the code.');
  });

  it('says why a line has no estimate with earlier rates where the requested date does not', () => {
    const without = (id: string, text: string) =>
      ({
        ...line,
        id,
        unavailable: { text },
        estimates: [],
      }) as unknown as Schemas['LineBodyResult'];
    const text = exportCsv(
      {
        lines: [without('1', 'Rates are not loaded.'), without('2', 'Rates are not loaded.')],
        note: '',
        provisional: {
          lines: [without('1', 'Set by the contractor.'), without('2', 'Rates are not loaded.')],
          totals: [],
          labels: [],
        },
      },
      () => '',
      '',
    );
    const [header, ...rows] = Papa.parse<string[]>(text, { skipEmptyLines: true }).data;
    expect(
      rows.map((r) => ['line', 'estimate', 'unavailable'].map((c) => r[header.indexOf(c)])),
    ).toEqual([
      ['1', 'requested', 'Rates are not loaded.'],
      ['2', 'requested', 'Rates are not loaded.'],
      ['1', 'provisional', 'Set by the contractor.'],
    ]);
    // Nothing was calculated, for that date or another.
    expect(rows[2][header.indexOf('date_basis')]).toBe('');
  });

  it('tells apart the settings, qualifying statuses and estimates shown side by side', () => {
    const [base] = line.estimates;
    const alternatives = (['facility', 'nonFacility'] as const).flatMap((setting) =>
      (['qp', 'notQp'] as const).map((qpStatus) => ({
        ...base,
        paymentSystem: 'pfs',
        setting,
        qpStatus,
      })),
    );
    const requested = { ...line, estimates: alternatives } as unknown as Schemas['LineBodyResult'];
    const provisional = {
      ...line,
      estimates: [
        {
          ...base,
          facts: {
            dateBasis: { text: 'Estimate with earlier rates, as of 2026-06-30' },
            defaults: [],
          },
        },
      ],
    } as unknown as Schemas['LineBodyResult'];
    const text = exportCsv(
      {
        lines: [requested],
        note: '',
        provisional: { lines: [provisional], totals: [], labels: [] },
        supplied: { lines: [line, { ...line, id: '2', estimates: [] }], totals: [], labels: [] },
      },
      () => '',
      '',
    );
    const [header, ...rows] = Papa.parse<string[]>(text, { skipEmptyLines: true }).data;
    const cells = (name: string) => rows.map((r) => r[header.indexOf(name)]);
    expect(cells('estimate')).toEqual([
      'requested',
      'requested',
      'requested',
      'requested',
      'provisional',
      'supplied',
    ]);
    expect(cells('setting').slice(0, 4)).toEqual([
      'facility',
      'facility',
      'nonFacility',
      'nonFacility',
    ]);
    expect(cells('qp_status').slice(0, 4)).toEqual(['qp', 'notQp', 'qp', 'notQp']);
    expect(cells('date_basis')[4]).toBe('Estimate with earlier rates, as of 2026-06-30');
  });
});
