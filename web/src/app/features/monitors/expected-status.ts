/**
 * The expected-status grammar of the API (ExpectedStatus.cs): up to ten comma separated codes or ranges. Both parsers
 * are tested with tests/shared/expected-status.json.
 */

export interface StatusRange {
  readonly from: number;
  readonly to: number;
}

export type ExpectedStatusResult =
  | { readonly ranges: readonly StatusRange[]; readonly canonical: string }
  | { readonly code: 'required' | 'too_many_items' | 'invalid_format' };

export const DEFAULT_EXPECTED_STATUS = '200-299';

const MAX_ITEMS = 10;

// Only spaces and tabs, so that both parsers agree on what whitespace is.
const ITEM = /^[ \t]*([1-5][0-9]{2})[ \t]*(?:-[ \t]*([1-5][0-9]{2})[ \t]*)?$/;

export function parseExpectedStatus(input: string): ExpectedStatusResult {
  if (/^[ \t]*$/.test(input)) {
    return { code: 'required' };
  }

  const items = input.split(',');
  if (items.length > MAX_ITEMS) {
    return { code: 'too_many_items' };
  }

  const ranges: StatusRange[] = [];
  for (const item of items) {
    const match = ITEM.exec(item);
    const from = Number(match?.[1]);
    const to = Number(match?.[2] ?? match?.[1]);
    if (!match || from > to) {
      return { code: 'invalid_format' };
    }
    if (!ranges.some((r) => r.from === from && r.to === to)) {
      ranges.push({ from, to });
    }
  }

  ranges.sort((a, b) => a.from - b.from || a.to - b.to);
  return { ranges, canonical: ranges.map((r) => (r.from === r.to ? `${r.from}` : `${r.from}-${r.to}`)).join(',') };
}

export function matchesStatus(ranges: readonly StatusRange[], status: number): boolean {
  return ranges.some((r) => r.from <= status && status <= r.to);
}
