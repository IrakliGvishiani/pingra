import { FormControl, FormGroup, ValidatorFn, Validators } from '@angular/forms';
import { StatusPageDto, StatusPageInput } from '../../core/api/models';

/** One monitor of the organization in the picker: shown on the page or not, under which public name. */
export interface MonitorChoice {
  readonly monitorId: string;
  readonly name: string;
  readonly shown: boolean;
  readonly displayName: string;
}

export interface StatusPageValues {
  readonly slug: string;
  readonly title: string;
  readonly description: string;
  readonly noIndex: boolean;
}

/** The rules of the server, so that most mistakes are shown before a request. The server decides. */
export function createStatusPageForm(page: StatusPageDto | null) {
  const text = (value: string, ...validators: ValidatorFn[]) => new FormControl(value, { nonNullable: true, validators });
  return new FormGroup({
    slug: text(page?.slug ?? '', Validators.required, Validators.minLength(3), Validators.maxLength(50), Validators.pattern(/^\s*[a-z0-9]+(?:-[a-z0-9]+)*\s*$/)),
    title: text(page?.title ?? '', Validators.required, Validators.maxLength(100)),
    description: text(page?.description ?? '', Validators.maxLength(500)),
    noIndex: new FormControl(page?.noIndex ?? false, { nonNullable: true }),
  });
}

export type StatusPageForm = ReturnType<typeof createStatusPageForm>;

/** Every monitor once, in the order of the list; the chosen ones keep their public names. */
export function monitorChoices(monitors: readonly { id: string; name: string }[], page: StatusPageDto | null): MonitorChoice[] {
  const shown = new Map((page?.monitors ?? []).map((m) => [m.monitorId, m.displayName]));
  return monitors.map((m) => ({ monitorId: m.id, name: m.name, shown: shown.has(m.id), displayName: shown.get(m.id) ?? m.name }));
}

export function toStatusPageInput(values: StatusPageValues, choices: readonly MonitorChoice[]): StatusPageInput {
  const description = values.description.trim();
  return {
    slug: values.slug.trim(),
    title: values.title.trim(),
    description: description === '' ? null : description,
    noIndex: values.noIndex,
    monitors: choices.filter((c) => c.shown).map((c) => ({ monitorId: c.monitorId, displayName: c.displayName.trim() })),
  };
}
