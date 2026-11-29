// Shared with ExpectedStatusTests.cs, so that both parsers stay equal.
import vectors from '../../../../../tests/shared/expected-status.json';
import { DEFAULT_EXPECTED_STATUS, matchesStatus, parseExpectedStatus } from './expected-status';

describe('Expected status (shared vectors)', () => {
  it('has vectors', () => {
    expect(vectors.valid.length).toBeGreaterThan(15);
    expect(vectors.invalid.length).toBeGreaterThan(30);
    expect(vectors.matches.length).toBeGreaterThan(3);
  });

  it('has the same default', () => expect(DEFAULT_EXPECTED_STATUS).toBe(vectors.default));

  for (const { input, canonical } of vectors.valid) {
    it(`accepts ${JSON.stringify(input)}`, () => {
      const result = parseExpectedStatus(input);
      expect('canonical' in result && result.canonical).toBe(canonical);
      const again = parseExpectedStatus(canonical);
      expect('canonical' in again && again.canonical).toBe(canonical);
    });
  }

  for (const { input, code } of vectors.invalid) {
    it(`refuses ${JSON.stringify(input)} with ${code}`, () => expect(parseExpectedStatus(input)).toEqual({ code }));
  }

  for (const { expression, match, noMatch } of vectors.matches) {
    it(`matches ${expression}`, () => {
      const result = parseExpectedStatus(expression);
      const ranges = 'ranges' in result ? result.ranges : [];
      expect(match.filter((status) => !matchesStatus(ranges, status))).toEqual([]);
      expect(noMatch.filter((status) => matchesStatus(ranges, status))).toEqual([]);
    });
  }
});
