import { AbstractControl, FormControl, FormGroup, ValidationErrors, Validators } from '@angular/forms';
import { ChannelDto, ChannelInput, ChannelScope, ChannelType } from '../../core/api/models';

export const TYPES: readonly ChannelType[] = ['Email', 'Webhook'];
export const SCOPES: readonly { value: ChannelScope; label: string }[] = [
  { value: 'AllMonitors', label: 'All monitors' },
  { value: 'Selected', label: 'Only selected monitors' },
];

/** Syntax only, like on the server, which decides. Plain HTTP is possible for hosts of the demo, which have no dot. */
export function checkTarget(type: ChannelType, value: string): string | null {
  const text = value.trim();
  if (type === 'Email') {
    return /^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(text) ? null : 'invalid_format';
  }
  if (text.includes('…')) {
    return 'masked_target';
  }

  const url = /\s|\\/.test(text) || !text.includes('://') ? null : URL.parse(text);
  if (url === null || url.hostname === '') {
    return 'invalid_format';
  }
  if (url.username !== '' || url.password !== '') {
    return 'webhook_credentials';
  }
  return url.protocol === 'https:' || (url.protocol === 'http:' && !/[.:]/.test(url.hostname)) ? null : 'webhook_scheme';
}

/** A webhook URL is never shown again, so an empty target of a stored webhook means "keep it". */
export function createChannelForm(channel: ChannelDto | null) {
  const type = new FormControl<ChannelType>(channel?.type ?? 'Email', { nonNullable: true });
  const target = new FormControl(channel !== null && !channel.isTargetMasked ? channel.target : '', {
    nonNullable: true,
    validators: [
      Validators.maxLength(2048),
      (control: AbstractControl<string>): ValidationErrors | null => {
        if (control.value.trim() === '') {
          return channel?.isTargetMasked ? null : { field: 'required' };
        }
        const problem = checkTarget(type.value, control.value);
        return problem === null ? null : { field: problem };
      },
    ],
  });
  type.valueChanges.subscribe(() => target.updateValueAndValidity());
  return new FormGroup({
    type,
    name: new FormControl(channel?.name ?? '', { nonNullable: true, validators: [Validators.required, Validators.maxLength(100)] }),
    target,
    scope: new FormControl<ChannelScope>(channel?.scope ?? 'AllMonitors', { nonNullable: true }),
    monitorIds: new FormControl<readonly string[]>(channel?.monitorIds ?? [], { nonNullable: true }),
  });
}

export type ChannelForm = ReturnType<typeof createChannelForm>;

export function toChannelInput(form: ChannelForm): ChannelInput {
  const value = form.getRawValue();
  return { ...value, target: value.target.trim(), monitorIds: value.scope === 'Selected' ? value.monitorIds : [] };
}

/** Only what differs. The type cannot change, and an empty target keeps the stored one. */
export function channelChanges(channel: ChannelDto, input: ChannelInput): Partial<ChannelInput> {
  const before: Partial<ChannelInput> = { name: channel.name, scope: channel.scope };
  const same = [...input.monitorIds].sort().join() === [...channel.monitorIds].sort().join();
  return {
    ...(input.name !== before.name ? { name: input.name } : {}),
    ...(input.target !== '' && input.target !== channel.target ? { target: input.target } : {}),
    ...(input.scope !== before.scope ? { scope: input.scope } : {}),
    // While it is for all monitors, the selection is kept as it is.
    ...(input.scope === 'Selected' && !same ? { monitorIds: input.monitorIds } : {}),
  };
}
