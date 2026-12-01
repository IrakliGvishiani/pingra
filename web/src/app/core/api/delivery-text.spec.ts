import { readableReasons } from '../../../testing/reasons';
import { DeliveryStatus } from './models';
import { causeText, deliveryText, resolvedText } from './error-messages';

describe('Texts of the outbox', () => {
  const say = (status: string, attempts = 1, lastError: string | null = null) =>
    deliveryText({ status: status as DeliveryStatus, attempts, lastError });

  it('has a sentence for every status', () => {
    expect(say('Pending', 0)).toBe('Waiting to be sent.');
    expect(say('Pending', 1, 'interrupted')).toBe('Not delivered yet: Pingra was interrupted while sending. It is tried again.');
    expect(say('Sent')).toBe('Delivered.');
    expect(say('Sent', 3)).toBe('Delivered after 3 attempts.');
    expect(say('Failed', 1, 'timeout')).toBe('Not delivered yet: the receiver did not answer in time. It is tried again.');
    expect(say('Dead', 0, 'channel_deleted')).toBe('Not delivered, and not tried again: the channel was deleted.');
    expect(say('Brand new')).toBe('The state of this message is unknown.');
  });

  for (const reason of readableReasons) {
    it(`explains ${reason}`, () => {
      expect(say('Dead', 1, reason)).not.toContain('unknown');
      expect(say('Dead', 1, reason)).not.toContain('_');
    });
  }

  for (const reason of ['brand_new', '', 'constructor', '__proto__', 'status_', 'status_abc', null]) {
    it(`is generic for the unknown reason ${JSON.stringify(reason)}`, () =>
      expect(say('Dead', 1, reason)).toBe('Not delivered, and not tried again: the reason is unknown.'));
  }

  for (const cause of ['Timeout', 'Dns', 'Connect', 'Tls', 'UnexpectedStatus', 'TooSlow', 'BodyMismatch', 'Blocked', 'TooManyRedirects']) {
    it(`explains the cause ${cause}`, () => expect(causeText(cause)).toMatch(/ /));
  }

  it('explains how an incident ended, and shows unknown values as they are', () => {
    expect(resolvedText('Recovered')).toBe('the monitor recovered');
    expect(resolvedText('MonitorPaused')).toBe('the monitor was paused');
    expect([resolvedText('New'), causeText('New')]).toEqual(['New', 'New']);
  });
});
