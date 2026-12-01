import { formatDuration } from './duration';

describe('Duration', () => {
  for (const [seconds, expected] of [
    [-5, '0 s'], [0, '0 s'], [59, '59 s'], [60, '1 min 0 s'], [200, '3 min 20 s'], [3600, '1 h 0 min'], [86_399, '23 h 59 min'], [180_000, '2 d 2 h'],
  ] as const) {
    it(`${seconds} seconds are ${expected}`, () => expect(formatDuration(seconds * 1000)).toBe(expected));
  }
});
