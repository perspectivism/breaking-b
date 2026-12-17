import { record, redo, start, undo } from './history';
import {
  type Worksheet,
  addLine,
  duplicateLine,
  emptyWorksheet,
  inSetting,
  markers,
  money,
  newLine,
  nextLine,
  problems,
  removeLine,
  request,
  setCode,
  setLine,
  setPlace,
  today,
} from './model';

// Codes here are HCPCS Level II; nothing is priced, so no amounts are expected.
const cane = newLine({ code: 'E0100', modifiers: ['NU'], dateOfService: '2026-05-01', units: '2' });

function sheet(...lines: Worksheet['lines']): Worksheet {
  return { ...emptyWorksheet, lines };
}

describe('Worksheet edits (WS-04)', () => {
  it('clears the inputs tied to the old code in the same edit, so one undo restores them', () => {
    const first = sheet({ ...cane, charge: '80.00' });
    let history = start(first);
    history = record(history, setCode(history.present, cane.key, 'E0105'));
    const changed = history.present.lines[0];
    expect([changed.code, changed.modifiers, changed.units, changed.charge]).toEqual([
      'E0105',
      [],
      '',
      '',
    ]);
    expect(changed.dateOfService).toBe('2026-05-01');
    expect(undo(history).present).toBe(first);
  });

  it('keeps the inputs when the code is unchanged', () => {
    const ws = sheet(cane);
    expect(setCode(ws, cane.key, 'E0100')).toBe(ws);
  });

  it('duplicates a line below the original with its upload marks and a new key', () => {
    const marked = { ...cane, uploadMarked: ['code' as const] };
    const ws = duplicateLine(sheet(marked, newLine()), marked.key);
    expect(ws.lines.map((l) => l.code)).toEqual(['E0100', 'E0100', '']);
    expect(ws.lines[1].key).not.toBe(marked.key);
    expect(ws.lines[1].uploadMarked).toEqual(['code']);
  });

  it('gives a new line the last date of service, with its upload mark', () => {
    const marked = {
      ...cane,
      dateOfService: '2026-03-02',
      uploadMarked: ['code' as const, 'dateOfService' as const],
    };
    expect(nextLine(sheet(marked), { code: 'E0105' })).toMatchObject({
      code: 'E0105',
      dateOfService: '2026-03-02',
      uploadMarked: ['dateOfService'],
    });
    expect(nextLine(sheet({ ...marked, uploadMarked: [] })).uploadMarked).toEqual([]);
    expect(nextLine(emptyWorksheet).dateOfService).toBe(today());
  });

  it('defaults the date of service to today', () => {
    expect(newLine().dateOfService).toBe(today());
  });
});

describe('A web rate chosen with Use this rate [ENG-13]', () => {
  const chosen = { ...cane, rateFinding: '00000000-0000-0000-0000-000000000001' };

  it('stops being used when the modifiers, date or ZIP code it was looked up for change', () => {
    for (const change of [{ modifiers: [] }, { dateOfService: '2026-06-01' }, { zip: '0' }]) {
      expect(setLine(sheet(chosen), chosen.key, change).lines[0].rateFinding).toBe('');
    }
    expect(setCode(sheet(chosen), chosen.key, 'E0105').lines[0].rateFinding).toBe('');
  });

  it('stays through other edits', () => {
    expect(setLine(sheet(chosen), chosen.key, { units: '3' }).lines[0].rateFinding).toBe(
      chosen.rateFinding,
    );
  });

  it("stops being used when the worksheet's place changes for a line that uses it", () => {
    const own = { ...chosen, key: 'own', zip: '1' };
    const lines = setPlace(sheet(chosen, own), { state: 'XX' }).lines;
    expect(lines.map((l) => l.rateFinding)).toEqual(['', chosen.rateFinding]);
  });
});

describe('Undo and redo (WS-07)', () => {
  it('returns a removed line to its position, and redoes the removal', () => {
    const other = newLine({ code: 'E0105' });
    let history = start(sheet(cane, other));
    history = record(history, removeLine(history.present, cane.key));
    history = undo(history);
    expect(history.present.lines.map((l) => l.key)).toEqual([cane.key, other.key]);
    expect(redo(history).present.lines.map((l) => l.key)).toEqual([other.key]);
  });

  it('drops redo after a new edit', () => {
    let history = start(sheet());
    history = record(history, addLine(history.present, cane));
    history = record(undo(history), addLine(sheet(), newLine()));
    expect(history.future).toEqual([]);
  });
});

describe('Markers (WS-07)', () => {
  it('marks a changed field and clears it when the value returns to its priced value', () => {
    const priced = sheet(cane);
    const edited = setLine(priced, cane.key, { units: '3' });
    const marks = markers(edited, priced);
    expect([...(marks.changed.get(cane.key) ?? [])]).toEqual(['units']);
    expect(marks.pending).toBe(true);
    const back = markers(setLine(edited, cane.key, { units: '2' }), priced);
    expect(back.changed.size).toBe(0);
    expect(back.pending).toBe(false);
  });

  it('marks an added line, and none before the first price', () => {
    const line = newLine();
    expect([...markers(addLine(sheet(cane), line), sheet(cane)).added]).toEqual([line.key]);
    expect(markers(sheet(cane), null).pending).toBe(false);
  });

  it('keeps an imported line replaced by an identical typed line pending', () => {
    const imported = { ...cane, uploadMarked: ['code' as const] };
    const typed = { ...imported, uploadMarked: [] };
    expect(markers(sheet(typed), sheet(imported)).pending).toBe(true);
  });
});

describe('Validation (DSN-09)', () => {
  it('blocks malformed input but not missing input', () => {
    expect(problems(sheet(newLine({ code: 'E0100', units: '' })))).toEqual([]);
    const bad = newLine({ code: 'E01', units: '0', zip: '1234' });
    expect(problems(sheet(bad)).map((p) => p.field)).toEqual(['code', 'units', 'zip']);
  });

  it('accepts a code with surrounding spaces in lowercase, stored in uppercase', () => {
    const typed = sheet(newLine({ code: ' e0100 ', modifiers: ['nu'] }));
    expect(problems(typed)).toEqual([]);
    const line = request(typed).body.lines?.[0];
    expect([line?.code, line?.modifiers]).toEqual(['E0100', ['NU']]);
  });

  it('refuses a synthetic test code, built here so no file holds it', () => {
    const synthetic = ['TEST', '0001'].join('-');
    expect(problems(sheet(newLine({ code: synthetic }))).map((p) => p.field)).toEqual(['code']);
  });

  it('reads an ordinary currency paste', () => {
    expect(money(' $1,234.50 ')).toBe('1234.50');
    expect(problems(sheet(newLine({ code: 'E0100', charge: '$1,234.50' })))).toEqual([]);
  });

  it('keeps a ZIP code with a leading zero', () => {
    const ws = { ...sheet(newLine({ code: 'E0100' })), zip: '00501' };
    expect(request(ws).body.lines?.[0].location).toEqual({ zip: '00501', state: undefined });
  });
});

describe('The request', () => {
  it('numbers lines by position and maps them back to their keys', () => {
    const other = newLine({ code: 'E0105', dateOfService: '2027-01-04' });
    const { body, ids } = request({
      ...sheet(cane, other),
      deductible: {
        '2026': { status: 'partlyMet', remaining: '$50.00' },
        '2027': { status: 'unknown', remaining: '' },
      },
    });
    expect(body.lines?.map((l) => l.id)).toEqual(['1', '2']);
    expect(ids.get(other.key)).toBe('2');
    expect(body.settings?.deductible).toEqual({
      '2026': { status: 'partlyMet', remaining: '50.00' },
    });
  });

  it('sends who provided the services, leaving out what is not set [WS-03] [ADJ-10]', () => {
    const { body } = request({
      ...sheet(cane),
      providerType: 'nursePractitioner',
      qpStatus: 'qp',
      mipsPercent: ' -2.25 ',
    });
    expect(body.settings?.providerType).toBe('nursePractitioner');
    expect(body.settings?.participation).toBeUndefined();
    expect(body.settings?.qpStatus).toBe('qp');
    expect(body.settings?.mipsPercent).toBe('-2.25');
  });

  it("sends a line's own qualifying status over the worksheet's [ADJ-10]", () => {
    const { body } = request({
      ...sheet({ ...cane, qpStatus: 'notQp' }, cane),
      qpStatus: 'qp',
    });
    expect(body.lines?.map((l) => l.qpStatus)).toEqual(['notQp', undefined]);
    expect(body.settings?.qpStatus).toBe('qp');
  });

  it('checks the MIPS adjustment against its shape [ADJ-04]', () => {
    expect(problems({ ...sheet(cane), mipsPercent: '0.5%' }).map((p) => p.field)).toEqual([
      'mipsPercent',
    ]);
    expect(problems({ ...sheet(cane), mipsPercent: '51' }).map((p) => p.field)).toEqual([
      'mipsPercent',
    ]);
    expect(problems({ ...sheet(cane), mipsPercent: '-2.25' })).toEqual([]);
  });

  it('prices by the state chosen for a ZIP code CMS does not list, never by that ZIP code (GEO-04)', () => {
    const ws = { ...sheet(cane), zip: '99999', state: 'xx' };
    expect(request(ws).body.lines?.[0].location).toEqual({ zip: undefined, state: 'XX' });
    const own = { ...ws, lines: [{ ...cane, zip: '00501' }] };
    expect(request(own).body.lines?.[0].location).toEqual({ zip: '00501', state: undefined });
  });

  it('sends the setting, and the ASC area only for an ambulatory surgical center [WS-03] [PS-04]', () => {
    const area = '7'.repeat(5);
    const asc = { ...sheet(cane), setting: 'asc', cbsa: ` ${area} ` };
    expect(request(asc).body.lines?.[0]).toEqual(
      expect.objectContaining({ setting: 'asc', location: { cbsa: area } }),
    );
    const office = { ...asc, setting: 'nonFacility' };
    expect(request(office).body.lines?.[0].location).toBeUndefined();
    expect(request(office).body.lines?.[0].setting).toBe('nonFacility');
    expect(problems({ ...asc, cbsa: '123' }).map((p) => p.field)).toEqual(['cbsa']);
    expect(problems({ ...asc, cbsa: '98' })).toEqual([]);
  });

  it('sends the hospital and its area fallback only for a hospital outpatient department [PS-06]', () => {
    const area = '7'.repeat(5);
    const hospital = { ...sheet(cane), setting: 'outpatientHospital', ccn: ' syn001 ', cbsa: area };
    expect(request(hospital).body.lines?.[0]).toEqual(
      expect.objectContaining({
        setting: 'outpatientHospital',
        location: { cbsa: area, ccn: 'SYN001' },
      }),
    );
    expect(request({ ...hospital, setting: 'asc' }).body.lines?.[0].location).toEqual({
      cbsa: area,
    });
    expect(request({ ...hospital, setting: 'facility' }).body.lines?.[0].location).toBeUndefined();
    expect(problems({ ...hospital, ccn: 'SYN01' }).map((p) => p.field)).toEqual(['ccn']);
    expect(problems({ ...hospital, ccn: 'SYN01', setting: 'asc' })).toEqual([]);
  });

  it('keeps the settings to choose from beside what the chosen setting needs [WS-02] [WS-03]', () => {
    const input = (name: string, choices: string[] = []) => ({
      input: name,
      choices,
      reason: 'Synthetic.',
    });
    const answer = (
      required: string[],
      optional: ReturnType<typeof input>[],
    ): Parameters<typeof inSetting>[0] => ({
      line: '1',
      required: required.map((r) => input(r)),
      optional,
      availablePricingDates: [],
      edits: [],
      paymentSystems: [],
      unavailable: null,
    });
    const any = answer([], [input('setting', ['facility', 'nonFacility', 'asc']), input('units')]);
    const chosen = answer(['cbsa'], [input('session'), input('units')]);
    const merged = inSetting(any, chosen);
    expect(merged.required.map((i) => i.input)).toEqual(['cbsa']);
    expect(merged.optional.map((i) => i.input)).toEqual(['setting', 'session', 'units']);
    expect(inSetting(any, undefined)).toBe(any);
  });

  // A synthetic typed rate (labeled synthetic); nothing is priced.
  it('sends a typed rate only with its payment system, and a new code clears it [ENG-13]', () => {
    const rated = { ...cane, suppliedRate: '$1,012.5', rateSystem: 'dmepos' };
    expect(request(sheet(rated)).body.lines?.[0].suppliedRate).toEqual({
      amount: '1012.5',
      paymentSystem: 'dmepos',
      source: 'user',
    });
    const unchosen = { ...rated, rateSystem: '' };
    expect(request(sheet(unchosen)).body.lines?.[0].suppliedRate).toBeUndefined();
    expect(problems(sheet(unchosen)).map((p) => p.message)).toEqual([
      'Choose the payment system your rate is for.',
    ]);
    // A setting goes only with a physician fee schedule rate, the ASC's being the facility one.
    expect(
      request({ ...sheet(rated), setting: 'asc' }).body.lines?.[0].suppliedRate?.setting,
    ).toBeUndefined();
    const physician = { ...rated, rateSystem: 'physician-fee-schedule' };
    expect(
      request({ ...sheet(physician), setting: 'asc' }).body.lines?.[0].suppliedRate?.setting,
    ).toBe('facility');
    expect(
      request({ ...sheet(physician), setting: 'nonFacility' }).body.lines?.[0].suppliedRate
        ?.setting,
    ).toBe('nonFacility');
    const recoded = setCode(sheet(rated), rated.key, 'E0105').lines[0];
    expect([recoded.suppliedRate, recoded.rateSystem]).toEqual(['', '']);
  });
});
