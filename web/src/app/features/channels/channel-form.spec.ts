import { channel } from '../../../testing/fakes';
import { channelChanges, checkTarget, createChannelForm, toChannelInput } from './channel-form';

describe('Channel form', () => {
  const cases: [Parameters<typeof checkTarget>[0], string, string | null][] = [
    ['Webhook', 'https://hooks.example.com/a?b=c', null],
    ['Webhook', ' https://hooks.example.com:8443/ ', null],
    ['Webhook', 'http://demo-target:8080/webhook-sink', null],
    ['Webhook', 'http://localhost:5090/webhook-sink', null],
    ['Webhook', 'http://hooks.example.com/', 'webhook_scheme'],
    ['Webhook', 'http://127.0.0.1/', 'webhook_scheme'],
    ['Webhook', 'http://[::1]/', 'webhook_scheme'],
    ['Webhook', 'ftp://hooks.example.com/', 'webhook_scheme'],
    ['Webhook', 'https://user:pass@hooks.example.com/', 'webhook_credentials'],
    ['Webhook', 'https://hooks.example.com/…', 'masked_target'],
    ['Webhook', 'hooks.example.com', 'invalid_format'],
    ['Webhook', 'https://a b.example.com/', 'invalid_format'],
    ['Webhook', 'https:\\\\hooks.example.com', 'invalid_format'],
    ['Webhook', 'bob@example.com', 'invalid_format'],
    ['Email', 'bob@example.com', null],
    ['Email', 'bob', 'invalid_format'],
    ['Email', 'https://hooks.example.com/', 'invalid_format'],
  ];
  for (const [type, value, expected] of cases) {
    it(`${type} "${value}" is ${expected ?? 'fine'}`, () => expect(checkTarget(type, value)).toBe(expected));
  }

  it('checks the target again when the type changes', () => {
    const form = createChannelForm(null);
    form.patchValue({ target: 'bob@example.com' });
    expect(form.controls.target.valid).toBe(true);
    form.patchValue({ type: 'Webhook' });
    expect(form.controls.target.errors).toEqual({ field: 'invalid_format' });
  });

  it('needs a target for a new channel, and for an email', () => {
    expect(createChannelForm(null).controls.target.errors).toEqual({ field: 'required' });
    const mail = createChannelForm(channel({ type: 'Email', target: 'bob@example.com', isTargetMasked: false }));
    mail.patchValue({ target: ' ' });
    expect(mail.controls.target.errors).toEqual({ field: 'required' });
  });

  it('never fills in a masked target, and keeps it when nothing is entered', () => {
    const stored = channel();
    const form = createChannelForm(stored);
    expect(form.controls.target.value).toBe('');
    expect(form.valid).toBe(true);
    expect(channelChanges(stored, toChannelInput(form))).toEqual({});
  });

  it('sends only what differs', () => {
    const stored = channel({ scope: 'Selected', monitorIds: ['a', 'b'] });
    const form = createChannelForm(stored);
    form.patchValue({ monitorIds: ['b', 'a'] });
    expect(channelChanges(stored, toChannelInput(form))).toEqual({});
    form.patchValue({ name: 'New', target: ' https://new.example.com/ ', monitorIds: ['b'] });
    expect(channelChanges(stored, toChannelInput(form))).toEqual({ name: 'New', target: 'https://new.example.com/', monitorIds: ['b'] });
    form.patchValue({ scope: 'AllMonitors' });
    expect(channelChanges(stored, toChannelInput(form))).toEqual({ name: 'New', target: 'https://new.example.com/', scope: 'AllMonitors' });
  });

  it('sends no monitors for a channel for all of them', () => {
    const form = createChannelForm(null);
    form.patchValue({ name: 'Mail', target: 'bob@example.com', monitorIds: ['a'] });
    expect(toChannelInput(form)).toEqual({ type: 'Email', name: 'Mail', target: 'bob@example.com', scope: 'AllMonitors', monitorIds: [] });
  });
});
