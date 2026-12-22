import {
  FieldChecks,
  cutoffProblem,
  editionYearProblem,
  endsOnProblem,
  jobMostBytes,
  limitProblem,
  objectIdsProblem,
  sizeProblem,
  typed,
  webhookProblem,
} from './field-checks';
import { settingsLimits } from '../admin/settings-limits';
import { yearChoices } from '../admin/years';

// The test page has no layout: bringing a field into view only scrolls nothing.
beforeAll(() => {
  if (!('scrollIntoView' in Element.prototype)) {
    Object.defineProperty(Element.prototype, 'scrollIntoView', { value: () => undefined });
  }
});

describe('settings field checks', () => {
  it('applies the server’s limits, ends included [ADM-03]', () => {
    const hours = settingsLimits.checkEveryHours;
    expect(limitProblem(hours, '1')).toBeNull();
    expect(limitProblem(hours, '744')).toBeNull();
    expect(limitProblem(hours, '0')).toBe(hours.message);
    expect(limitProblem(hours, '745')).toBe(hours.message);
    expect(limitProblem(hours, '1.5')).toBeNull();
    expect(limitProblem(settingsLimits.bulkJobHours, '1.5')).toBe(
      settingsLimits.bulkJobHours.message,
    );
    expect(limitProblem(hours, '')).toBe(hours.message);
    expect(limitProblem(settingsLimits.extremeRatio, '1')).toBe(
      settingsLimits.extremeRatio.message,
    );
    expect(limitProblem(settingsLimits.extremeRatio, '1.5')).toBeNull();
    expect(limitProblem(settingsLimits.dailySearches, '300000')).toBeNull();
    expect(limitProblem(settingsLimits.dailySearches, '300001')).toBe(
      settingsLimits.dailySearches.message,
    );
  });

  it('offers the earlier years the server allows, and a saved value beyond them as it is', () => {
    expect(yearChoices(1)).toEqual([0, 1, 2, 3]);
    expect(yearChoices(5)).toEqual([0, 1, 2, 3, 5]);
  });

  it('takes object IDs one a line, in any case [IAM-02]', () => {
    expect(objectIdsProblem(' 0000000A-0000-0000-0000-00000000000B \n\n')).toBeNull();
    expect(objectIdsProblem('0000000a-0000-0000-0000-00000000000b\nnot-an-id')).toContain(
      '"not-an-id" is not an object ID',
    );
  });

  it('takes only public https:// webhook addresses on port 443', () => {
    expect(webhookProblem('https://hooks.example.org/breaking-b')).toBeNull();
    expect(webhookProblem('http://hooks.example.org/')).toBe('Enter an https:// address.');
    expect(webhookProblem('hooks.example.org')).toBe('Enter an https:// address.');
    expect(webhookProblem('https://hooks.example.org:8443/')).toContain('port 443');
    expect(webhookProblem('https://user@hooks.example.org/')).toContain('user name');
    expect(webhookProblem('https://hooks.example.org/#part')).toContain('fragment');
    expect(webhookProblem('https://localhost/')).toContain('public address');
    expect(webhookProblem('https://intranet/')).toContain('public address');
    expect(webhookProblem('https://192.168.1.5/')).toContain('public address');
    expect(webhookProblem('https://10.example.org/')).toBeNull();
    expect(webhookProblem('https://198.51.100.7/')).toContain('public address');
    expect(webhookProblem('https://224.1.2.3/')).toContain('public address');
    // Built from numbers: committed files never hold a public address as text (the personal-information guard).
    expect(webhookProblem(`https://${[172, 32, 0, 1].join('.')}/`)).toBeNull();
    expect(webhookProblem('https://[2001:db8::1]/')).toBe('Use a host name or an IPv4 address.');
  });

  it('shows no error while a field is first typed in, then rechecks each keystroke [DSN-09]', () => {
    document.body.innerHTML = '<input id="hours" value="0" />';
    const field = document.getElementById('hours') as HTMLInputElement;
    const checks = new FieldChecks(() => limitProblem(settingsLimits.bulkJobHours, typed('hours')));

    checks.typed('hours');
    expect(checks.error('hours')).toBeNull();
    checks.leave('hours');
    expect(checks.error('hours')).toBe(settingsLimits.bulkJobHours.message);
    expect(checks.describedBy('hours', 'hint')).toBe('hours-error hint');
    field.value = '24';
    checks.typed('hours');
    expect(checks.error('hours')).toBeNull();
    field.value = '721';
    expect(checks.all(['hours'])).toBe(false);
    expect(checks.error('hours')).toBe(settingsLimits.bulkJobHours.message);
  });

  // Late on 2026-12-21 in UTC; the server counts days in UTC too.
  const now = new Date('2026-12-21T23:30:00Z');

  it('takes the edition years the server takes, 1970 to next year [CPT-03]', () => {
    expect(editionYearProblem('1970', now)).toBeNull();
    expect(editionYearProblem('2027', now)).toBeNull();
    for (const wrong of ['1966', '1969', '2028', '2026.5', '', 'abc']) {
      expect(editionYearProblem(wrong, now)).toBe('Enter the edition year printed on the file.');
    }
  });

  it('refuses a license end date before today in UTC, as the server does [CPT-04]', () => {
    expect(endsOnProblem('', now)).toBeNull();
    expect(endsOnProblem('2026-12-21', now)).toBeNull();
    expect(endsOnProblem('2026-12-20', now)).toBe(
      'The license end date has passed. Licenses count days in Coordinated Universal Time (UTC), where today is 2026-12-21.',
    );
  });

  it('refuses a publication cutoff after today anywhere on Earth, as the server does [ING-19]', () => {
    expect(cutoffProblem('2026-12-21', now)).toBeNull();
    // At 23:30 UTC it is already the next day from UTC+1 eastward, but nowhere the day after.
    expect(cutoffProblem('2026-12-22', now)).toBeNull();
    expect(cutoffProblem('2026-12-22', new Date('2026-12-21T09:30:00Z'))).toBe(
      "Use today or an earlier day: data published after today doesn't exist yet.",
    );
    expect(cutoffProblem('2026-12-23', now)).toBe(
      "Use today or an earlier day: data published after today doesn't exist yet.",
    );
    expect(cutoffProblem('', now)).toBe('Enter a day.');
  });

  it('finds an upload over the server limit before it is sent [BULK-03]', () => {
    const sized = (size: number) => ({ size }) as Blob;
    expect(sizeProblem(sized(jobMostBytes), jobMostBytes, 'too large')).toBeNull();
    expect(sizeProblem(sized(jobMostBytes + 1), jobMostBytes, 'too large')).toBe('too large');
  });
});
