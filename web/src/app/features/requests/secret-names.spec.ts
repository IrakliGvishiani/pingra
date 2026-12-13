import contract from '../../../../../tests/contracts/secret-names.json';
import { isSecretLike } from './secret-names';

/**
 * The table is shared with the server (Pingra.Domain.Tests, SecretNamesContractTests): both implementations of the name heuristic
 * must agree on every row.
 */
describe('Secret names agree with the shared table (tests/contracts/secret-names.json)', () => {
  it('has secret and plain names', () => {
    expect(contract.names.filter((row) => row.secret).length).toBeGreaterThanOrEqual(20);
    expect(contract.names.filter((row) => !row.secret).length).toBeGreaterThanOrEqual(15);
  });

  for (const row of contract.names) {
    it(`${row.kind} ${JSON.stringify(row.name)} is ${row.secret ? '' : 'not '}secret`, () => expect(isSecretLike(row.name)).toBe(row.secret));
  }
});
