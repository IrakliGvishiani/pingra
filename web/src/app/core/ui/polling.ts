import { Clock, PageVisibility } from '../platform/tokens';

/**
 * Repeats a task while the tab is visible. Hidden tabs ask for nothing. A tab that becomes visible again is brought up
 * to date at once. The next run is planned when the last one ended, so slow answers never overlap.
 */
export class Polling {
  private cancelTimer: (() => void) | null = null;
  private readonly stopListening: () => void;
  private stopped = false;
  private running = false;

  constructor(
    private readonly clock: Clock,
    private readonly visibility: PageVisibility,
    private readonly intervalMs: number,
    private readonly task: () => Promise<unknown>,
  ) {
    this.stopListening = visibility.onChange(() => (visibility.visible() ? void this.run() : this.cancel()));
    this.plan();
  }

  stop(): void {
    this.stopped = true;
    this.cancel();
    this.stopListening();
  }

  private plan(): void {
    this.cancel();
    if (!this.stopped && this.visibility.visible()) {
      this.cancelTimer = this.clock.schedule(() => void this.run(), this.intervalMs);
    }
  }

  private cancel(): void {
    this.cancelTimer?.();
    this.cancelTimer = null;
  }

  private async run(): Promise<void> {
    this.cancel();
    if (this.running || this.stopped) {
      return;
    }

    this.running = true;
    try {
      await this.task();
    } finally {
      this.running = false;
      this.plan();
    }
  }
}
