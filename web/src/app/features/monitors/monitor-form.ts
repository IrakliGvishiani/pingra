import { AbstractControl, FormArray, FormControl, FormGroup, ValidationErrors, Validators } from '@angular/forms';
import { MonitorDto, MonitorHeaderDto, MonitorHeaderInput, MonitorInput, MonitorMethod } from '../../core/api/models';
import { DEFAULT_EXPECTED_STATUS, parseExpectedStatus } from './expected-status';

export const METHODS: readonly MonitorMethod[] = ['GET', 'HEAD', 'POST'];
export const MAX_HEADERS = 20;

const TOKEN = /^[A-Za-z0-9!#$%&'*+\-.^_`|~]+$/;
const FORBIDDEN = /^(?:host|content-length|transfer-encoding|connection|upgrade|keep-alive|te|trailer|proxy-.*|sec-.*)$/i;

const text = (value: string, ...validators: ((c: AbstractControl) => ValidationErrors | null)[]) =>
  new FormControl(value, { nonNullable: true, validators });

const whole = (value: number | null, min: number, max: number, required: boolean) =>
  new FormControl(value, [
    ...(required ? [Validators.required] : []),
    Validators.min(min),
    Validators.max(max),
    (c: AbstractControl) => (c.value === null || Number.isInteger(c.value) ? null : { field: 'invalid_format' }),
  ]);

function expectedStatusValidator(control: AbstractControl<string>): ValidationErrors | null {
  const result = parseExpectedStatus(control.value);
  return 'code' in result ? { field: result.code } : null;
}

function headerNameValidator(control: AbstractControl<string>): ValidationErrors | null {
  const name = control.value;
  if (name === '') {
    return { field: 'required' };
  }
  return !TOKEN.test(name) ? { field: 'invalid_name' } : FORBIDDEN.test(name) ? { field: 'forbidden_header' } : null;
}

/** A row of the headers editor. `stored` is the name of the secret header whose value the server already has. */
export class HeaderRow extends FormGroup<{
  name: FormControl<string>;
  value: FormControl<string>;
  isSecret: FormControl<boolean>;
}> {
  private readonly stored: string | null;
  private originChanged = false;

  constructor(header: MonitorHeaderDto | null = null) {
    super({
      name: text(header?.name ?? '', headerNameValidator, Validators.maxLength(100)),
      value: text(header?.value ?? '', Validators.maxLength(1024)),
      isSecret: new FormControl(header?.isSecret ?? false, { nonNullable: true }),
    });
    this.stored = header?.isSecret && header.hasValue ? header.name.toLowerCase() : null;

    const { name, value, isSecret } = this.controls;
    value.addValidators(() => this.valueError());
    value.updateValueAndValidity();
    // Whether an empty value is allowed depends on both.
    name.valueChanges.subscribe(() => value.updateValueAndValidity());
    isSecret.valueChanges.subscribe(() => value.updateValueAndValidity());
  }

  /** An empty value keeps the one that is stored under this name, as long as the address stays on the same server. */
  canKeep(): boolean {
    return this.isStored() && !this.originChanged;
  }

  /** The stored value was entered for another server and is not sent to a new one. */
  mustReenter(): boolean {
    return this.isStored() && this.originChanged;
  }

  setOriginChanged(changed: boolean): void {
    if (this.originChanged !== changed) {
      this.originChanged = changed;
      this.controls.value.updateValueAndValidity();
    }
  }

  toInput(): MonitorHeaderInput {
    const { name, value, isSecret } = this.getRawValue();
    return { name, value: value === '' ? null : value, isSecret };
  }

  private isStored(): boolean {
    const { name, isSecret } = this.controls;
    return this.stored !== null && isSecret.value && name.value.toLowerCase() === this.stored;
  }

  private valueError(): ValidationErrors | null {
    const { value, isSecret } = this.controls;
    if (value.value !== '') {
      return /^[\t\x20-\x7e]*$/.test(value.value) ? null : { field: 'invalid_value' };
    }
    if (this.canKeep()) {
      return null;
    }
    return { field: isSecret.value ? 'secret_header_value_required' : 'required' };
  }
}

export function createMonitorForm(monitor: MonitorDto | null, defaultInterval: number) {
  // Answers to HEAD have no body. The fields depend on each other, so the rule looks at both.
  const searchable = (control: AbstractControl<string>): ValidationErrors | null =>
    control.value !== '' && control.parent?.get('method')?.value === 'HEAD' ? { field: 'body_contains_not_allowed_for_head' } : null;
  const form = new FormGroup({
    name: text(monitor?.name ?? '', Validators.required, Validators.maxLength(100)),
    url: text(monitor?.url ?? '', Validators.required, Validators.maxLength(2048)),
    method: new FormControl<MonitorMethod>(monitor?.method ?? 'GET', { nonNullable: true }),
    body: text(monitor?.body ?? '', Validators.maxLength(10_240)),
    intervalSeconds: new FormControl(monitor?.intervalSeconds ?? defaultInterval, { nonNullable: true }),
    timeoutSeconds: whole(monitor?.timeoutSeconds ?? 10, 1, 60, true),
    expectedStatus: text(monitor?.expectedStatus ?? DEFAULT_EXPECTED_STATUS, expectedStatusValidator),
    maxResponseMs: whole(monitor?.maxResponseMs ?? null, 100, 60_000, false),
    bodyContains: text(monitor?.bodyContains ?? '', Validators.maxLength(200), searchable),
    failureThreshold: whole(monitor?.failureThreshold ?? 3, 1, 10, true),
    recoveryThreshold: whole(monitor?.recoveryThreshold ?? 2, 1, 10, true),
    headers: new FormArray<HeaderRow>((monitor?.headers ?? []).map((header) => new HeaderRow(header))),
  });

  form.controls.bodyContains.updateValueAndValidity();
  form.controls.method.valueChanges.subscribe(() => form.controls.bodyContains.updateValueAndValidity());
  if (monitor !== null) {
    const stored = origin(monitor.url);
    form.controls.url.valueChanges.subscribe((url) =>
      form.controls.headers.controls.forEach((row) => row.setOriginChanged(origin(url) !== stored)),
    );
  }
  return form;
}

/** Scheme, host and port, normalized. The server compares in the same way and decides. */
function origin(url: string): string | null {
  return URL.parse(url)?.origin ?? null;
}

export type MonitorForm = ReturnType<typeof createMonitorForm>;

export function toInput(form: MonitorForm): MonitorInput {
  const value = form.getRawValue();
  return {
    ...value,
    body: value.method === 'POST' && value.body !== '' ? value.body : null,
    bodyContains: value.bodyContains === '' ? null : value.bodyContains,
    headers: form.controls.headers.controls.map((row) => row.toInput()),
  };
}

/** Only what differs, so that parallel edits of other fields are kept and the audit names what really changed. */
export function changes(before: MonitorInput, after: MonitorInput): Partial<MonitorInput> {
  return Object.fromEntries(
    Object.entries(after).filter(([key, value]) => JSON.stringify(value) !== JSON.stringify(before[key as keyof MonitorInput])),
  );
}
