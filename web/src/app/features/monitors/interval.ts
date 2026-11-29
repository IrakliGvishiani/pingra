const CHOICES = [30, 60, 120, 300, 600, 900, 1800, 3600, 21600, 43200, 86400];

/** What the plan allows. A value that is already stored stays selectable, also when it is not one of the choices. */
export function intervalOptions(planMinimum: number, stored: number | null): readonly number[] {
  const options = CHOICES.filter((seconds) => seconds >= planMinimum);
  return stored === null || options.includes(stored) ? options : [...options, stored].sort((a, b) => a - b);
}

export function formatInterval(seconds: number): string {
  const [amount, unit] =
    seconds % 3600 === 0 ? [seconds / 3600, 'hour'] : seconds % 60 === 0 ? [seconds / 60, 'minute'] : [seconds, 'second'];
  return `${amount} ${unit}${amount === 1 ? '' : 's'}`;
}
