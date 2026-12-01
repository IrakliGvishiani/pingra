import { FakeClock, FakeVisibility, settle } from '../../../testing/fakes';
import { Polling } from './polling';

describe('Polling', () => {
  let clock: FakeClock;
  let visibility: FakeVisibility;
  let runs: number;
  let polling: Polling;

  beforeEach(() => {
    clock = new FakeClock();
    visibility = new FakeVisibility();
    runs = 0;
    polling = new Polling(clock, visibility, 15_000, async () => void runs++);
  });

  const advance = async (ms: number) => {
    clock.advance(ms);
    await settle();
  };

  it('repeats in the interval, not before', async () => {
    await advance(14_999);
    expect(runs).toBe(0);
    await advance(1);
    expect(runs).toBe(1);
    await advance(15_000);
    expect(runs).toBe(2);
  });

  it('asks for nothing while the tab is hidden', async () => {
    visibility.set(false);
    await advance(120_000);
    expect(runs).toBe(0);
  });

  it('catches up once when the tab becomes visible, and goes on', async () => {
    visibility.set(false);
    await advance(120_000);
    visibility.set(true);
    await settle();
    expect(runs).toBe(1);
    await advance(15_000);
    expect(runs).toBe(2);
  });

  it('does not start in a hidden tab', async () => {
    polling.stop();
    visibility.set(false);
    polling = new Polling(clock, visibility, 15_000, async () => void runs++);
    await advance(60_000);
    expect(runs).toBe(0);
  });

  it('ends for good', async () => {
    polling.stop();
    await advance(60_000);
    visibility.set(false);
    visibility.set(true);
    await settle();
    expect(runs).toBe(0);
    expect(visibility.listeners).toBe(0);
  });

  it('never overlaps and waits the whole interval after a slow run', async () => {
    polling.stop();
    let finish = () => undefined as void;
    polling = new Polling(clock, visibility, 15_000, () => {
      runs++;
      return new Promise<void>((resolve) => (finish = resolve));
    });
    await advance(15_000);
    await advance(60_000);
    visibility.set(false);
    visibility.set(true);
    await settle();
    expect(runs).toBe(1);
    finish();
    await settle();
    await advance(14_999);
    expect(runs).toBe(1);
    await advance(1);
    expect(runs).toBe(2);
  });

  it('goes on after a task that handled its own failure', async () => {
    polling.stop();
    polling = new Polling(clock, visibility, 15_000, () => {
      runs++;
      return Promise.resolve(null);
    });
    await advance(15_000);
    await advance(15_000);
    expect(runs).toBe(2);
  });

  it('does not plan a run when it was stopped during one', async () => {
    polling.stop();
    let finish = () => undefined as void;
    polling = new Polling(clock, visibility, 15_000, () => {
      runs++;
      return new Promise<void>((resolve) => (finish = resolve));
    });
    await advance(15_000);
    polling.stop();
    finish();
    await settle();
    await advance(60_000);
    expect(runs).toBe(1);
  });
});
