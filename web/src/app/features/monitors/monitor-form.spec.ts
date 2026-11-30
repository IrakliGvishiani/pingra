import { monitor } from '../../../testing/fakes';
import { ApiError } from '../../core/api/api-error';
import { applyFieldErrors } from '../../core/ui/form-error';
import { formatInterval, intervalOptions } from './interval';
import { HeaderRow, changes, createMonitorForm, toInput } from './monitor-form';

const SECRET = { name: 'Authorization', isSecret: true, hasValue: true, value: null };
const PLAIN = { name: 'Accept', isSecret: false, hasValue: true, value: 'text/plain' };
const fieldError = (row: HeaderRow, control: 'name' | 'value') => row.controls[control].errors?.['field'];

describe('Interval options', () => {
  it('contain only what the plan allows', () => {
    expect(intervalOptions(300, null)[0]).toBe(300);
    expect(intervalOptions(30, null)[0]).toBe(30);
    expect(intervalOptions(301, null)).not.toContain(300);
  });

  it('keep the stored interval after a downgrade, once and in order', () => {
    expect(intervalOptions(300, 60).slice(0, 2)).toEqual([60, 300]);
    expect(intervalOptions(300, 450).slice(0, 3)).toEqual([300, 450, 600]);
    expect(intervalOptions(300, 300)).toEqual(intervalOptions(300, null));
  });

  for (const [seconds, text] of [[30, '30 seconds'], [60, '1 minute'], [90, '90 seconds'], [300, '5 minutes'], [3600, '1 hour'], [86400, '24 hours']] as const) {
    it(`reads as ${text}`, () => expect(formatInterval(seconds)).toBe(text));
  }
});

describe('Header row', () => {
  it('keeps a stored secret without a value, and never has it', () => {
    const row = new HeaderRow(SECRET);
    expect(row.controls.value.value).toBe('');
    expect(row.valid).toBe(true);
    expect(row.canKeep()).toBe(true);
    expect(row.toInput()).toEqual({ name: 'Authorization', value: null, isSecret: true });
  });

  it('keeps it also when only the case of the name changes', () => {
    const row = new HeaderRow(SECRET);
    row.controls.name.setValue('AUTHORIZATION');
    expect(row.valid).toBe(true);
  });

  it('needs the value after renaming', () => {
    const row = new HeaderRow(SECRET);
    row.controls.name.setValue('X-Other');
    expect(fieldError(row, 'value')).toBe('secret_header_value_required');
    row.controls.value.setValue('new');
    expect(row.valid).toBe(true);
  });

  it('needs the value when a secret becomes plain, and can go back', () => {
    const row = new HeaderRow(SECRET);
    row.controls.isSecret.setValue(false);
    expect(fieldError(row, 'value')).toBe('required');
    row.controls.isSecret.setValue(true);
    expect(row.valid).toBe(true);
  });

  it('needs the value when a plain header becomes secret without one', () => {
    const row = new HeaderRow(PLAIN);
    row.controls.isSecret.setValue(true);
    row.controls.value.setValue('');
    expect(fieldError(row, 'value')).toBe('secret_header_value_required');
  });

  it('sends a new value of a secret', () => {
    const row = new HeaderRow(SECRET);
    row.controls.value.setValue('new');
    expect(row.toInput().value).toBe('new');
  });

  for (const [name, code] of [
    ['', 'required'], ['a b', 'invalid_name'], ['X:', 'invalid_name'], ['Ä', 'invalid_name'], ['Host', 'forbidden_header'],
    ['content-length', 'forbidden_header'], ['Transfer-Encoding', 'forbidden_header'], ['Connection', 'forbidden_header'],
    ['Upgrade', 'forbidden_header'], ['Keep-Alive', 'forbidden_header'], ['TE', 'forbidden_header'], ['Trailer', 'forbidden_header'],
    ['Proxy-Authorization', 'forbidden_header'], ['sec-fetch-site', 'forbidden_header'],
  ]) {
    it(`refuses the name "${name}"`, () => {
      const row = new HeaderRow();
      row.controls.name.setValue(name);
      expect(fieldError(row, 'name')).toBe(code);
    });
  }

  for (const name of ['X-Api-Key', 'Hostname', 'Test', 'Security', 'Proxy']) {
    it(`accepts the name "${name}"`, () => {
      const row = new HeaderRow();
      row.controls.name.setValue(name);
      expect(row.controls.name.valid).toBe(true);
    });
  }

  for (const value of ['a\r\nb', 'ä', '\u0000']) {
    it(`refuses the value ${JSON.stringify(value)}`, () => {
      const row = new HeaderRow(PLAIN);
      row.controls.value.setValue(value);
      expect(fieldError(row, 'value')).toBe('invalid_value');
    });
  }
});

describe('Monitor form', () => {
  it('starts with the defaults of the API', () => {
    expect(toInput(createMonitorForm(null, 300))).toEqual({
      name: '', url: '', method: 'GET', body: null, headers: [], expectedStatus: '200-299', maxResponseMs: null, bodyContains: null,
      intervalSeconds: 300, timeoutSeconds: 10, failureThreshold: 3, recoveryThreshold: 2,
    });
  });

  it('is valid with what the API sent', () => expect(createMonitorForm(monitor({ headers: [SECRET, PLAIN] }), 300).valid).toBe(true));

  for (const [field, value] of [
    ['name', ''], ['name', 'n'.repeat(101)], ['url', ''], ['url', 'u'.repeat(2049)], ['expectedStatus', ''], ['expectedStatus', '2xx'],
    ['timeoutSeconds', null], ['timeoutSeconds', 0], ['timeoutSeconds', 61], ['timeoutSeconds', 1.5], ['maxResponseMs', 99],
    ['maxResponseMs', 60_001], ['bodyContains', 'b'.repeat(201)], ['failureThreshold', 11], ['recoveryThreshold', 0],
    ['recoveryThreshold', null], ['body', 'b'.repeat(10_241)],
  ] as const) {
    it(`refuses ${field} = ${String(value).slice(0, 10)}`, () => {
      const form = createMonitorForm(monitor(), 300);
      form.get(field)!.setValue(value);
      expect(form.get(field)!.invalid).toBe(true);
    });
  }

  it('sends a body only with POST', () => {
    const form = createMonitorForm(monitor({ method: 'POST', body: 'x' }), 300);
    expect(toInput(form).body).toBe('x');
    form.controls.method.setValue('GET');
    expect(toInput(form).body).toBeNull();
  });

  it('knows that answers to HEAD cannot be searched, whichever field changes last', () => {
    const form = createMonitorForm(monitor({ bodyContains: 'ok' }), 300);
    form.controls.method.setValue('HEAD');
    expect(form.controls.bodyContains.errors).toEqual({ field: 'body_contains_not_allowed_for_head' });
    form.controls.method.setValue('POST');
    expect(form.valid).toBe(true);
    form.controls.method.setValue('HEAD');
    form.controls.bodyContains.setValue('');
    expect(form.valid).toBe(true);
    form.controls.bodyContains.setValue('x');
    expect(form.valid).toBe(false);
    expect(createMonitorForm(monitor({ method: 'HEAD', bodyContains: 'old' }), 300).valid).toBe(false);
  });

  it('finds only what changed', () => {
    const form = createMonitorForm(monitor({ headers: [SECRET] }), 300);
    const before = toInput(form);
    expect(changes(before, toInput(form))).toEqual({});
    form.controls.name.setValue('New');
    expect(changes(before, toInput(form))).toEqual({ name: 'New' });
    form.controls.headers.at(0).controls.value.setValue('v');
    expect(Object.keys(changes(before, toInput(form)))).toEqual(['name', 'headers']);
  });

  for (const [url, same] of [
    ['https://example.com/other?x=1', true], ['HTTPS://EXAMPLE.com:443/', true], ['http://example.com/', false],
    ['https://example.org/', false], ['https://example.com:8443/', false], ['https://example.com.evil.example/', false],
  ] as const) {
    it(`${same ? 'keeps' : 'asks again for'} stored secrets with ${url}`, () => {
      const form = createMonitorForm(monitor({ headers: [SECRET, PLAIN] }), 300);
      const [secret, plain] = form.controls.headers.controls;
      form.controls.url.setValue(url);
      expect([secret.canKeep(), secret.mustReenter()]).toEqual([same, !same]);
      expect(fieldError(secret, 'value')).toBe(same ? undefined : 'secret_header_value_required');
      expect(plain.valid).toBe(true);

      secret.controls.value.setValue('again');
      expect(form.valid).toBe(true);
      secret.controls.value.setValue('');
      form.controls.url.setValue('https://example.com/');
      expect(secret.canKeep()).toBe(true);
      expect(form.valid).toBe(true);
    });
  }

  it('puts field codes of the API on the fields, also inside the headers', () => {
    const form = createMonitorForm(monitor({ headers: [PLAIN, SECRET] }), 300);
    applyFieldErrors(
      form,
      new ApiError(400, 'validation_failed', {
        url: ['credentials_not_allowed'], 'headers[1].value': ['secret_header_value_required'], 'headers[9].name': ['x'], headers: ['too_many'],
      }),
    );
    expect(form.controls.url.errors).toEqual({ api: ['credentials_not_allowed'] });
    expect(form.controls.headers.at(1).controls.value.errors).toEqual({ api: ['secret_header_value_required'] });
    expect(form.controls.headers.at(0).valid).toBe(true);
    expect(form.controls.headers.hasError('api')).toBe(true);
  });
});
