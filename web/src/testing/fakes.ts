import { EnvironmentProviders, Provider } from '@angular/core';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { CheckResultDto, MonitorDto, MonitorStatsDto } from '../app/core/api/models';
import { authInterceptor } from '../app/core/auth/auth.interceptor';
import { ToastService } from '../app/core/ui/toast.service';
import { CHART_LOADER, ChartFactory, ChartPoint } from '../app/core/platform/chart';
import {
  BROADCAST_CHANNEL,
  CLOCK,
  Channel,
  Clock,
  KeyValueStorage,
  LOCAL_STORAGE,
  Locks,
  PAGE_VISIBILITY,
  PageVisibility,
  SESSION_STORAGE,
  WEB_LOCKS,
} from '../app/core/platform/tokens';

export class FakeClock implements Clock {
  private time = Date.UTC(2026, 10, 29, 12);
  private timers: { at: number; callback: () => void }[] = [];

  now(): Date {
    return new Date(this.time);
  }

  schedule(callback: () => void, delayMs: number): () => void {
    const timer = { at: this.time + delayMs, callback };
    this.timers.push(timer);
    return () => (this.timers = this.timers.filter((t) => t !== timer));
  }

  /** Moves the time and runs what became due. */
  advance(ms: number): void {
    this.time += ms;
    const due = this.timers.filter((t) => t.at <= this.time);
    this.timers = this.timers.filter((t) => t.at > this.time);
    due.forEach((t) => t.callback());
  }

  /** Moves the time without running timers, like a laptop that slept. */
  sleep(ms: number): void {
    this.time += ms;
  }
}

/** Exclusive locks that several tabs (injectors) share, like navigator.locks. */
export class FakeLocks implements Locks {
  private tail: Promise<unknown> = Promise.resolve();
  readonly names: string[] = [];

  request<T>(name: string, callback: () => Promise<T>): Promise<T> {
    this.names.push(name);
    const result = this.tail.then(callback);
    this.tail = result.catch(() => undefined);
    return result;
  }
}

/** Connects the channels of several tabs. As in a browser, a tab does not hear itself. */
export class FakeChannelHub {
  private readonly listeners: { tab: object; listener: (message: unknown) => void }[] = [];
  readonly posted: string[] = [];

  open = (): Channel => {
    const tab = {};
    return {
      post: (message) => {
        this.posted.push(message);
        this.listeners.filter((l) => l.tab !== tab).forEach((l) => l.listener(message));
      },
      listen: (listener) => this.listeners.push({ tab, listener }),
    };
  };
}

export class MemoryStorage implements KeyValueStorage {
  readonly items = new Map<string, string>();
  getItem = (key: string) => this.items.get(key) ?? null;
  setItem = (key: string, value: string) => void this.items.set(key, value);
  removeItem = (key: string) => void this.items.delete(key);
}

export class FakeToast {
  readonly messages: string[] = [];
  show(message: string): void {
    this.messages.push(message);
  }
}

export class FakeVisibility implements PageVisibility {
  private shown = true;
  private readonly callbacks = new Set<() => void>();

  get listeners(): number {
    return this.callbacks.size;
  }

  visible(): boolean {
    return this.shown;
  }

  onChange(listener: () => void): () => void {
    this.callbacks.add(listener);
    return () => this.callbacks.delete(listener);
  }

  set(shown: boolean): void {
    this.shown = shown;
    this.callbacks.forEach((callback) => callback());
  }
}

/** Remembers what would be drawn. */
export class FakeChart {
  loads = 0;
  destroyed = 0;
  fails = false;
  points: readonly ChartPoint[] = [];

  load = async (): Promise<ChartFactory> => {
    this.loads++;
    if (this.fails) {
      throw new Error('not loaded');
    }
    return () => ({ update: (points) => (this.points = points), destroy: () => this.destroyed++ });
  };
}

export class Boundaries {
  readonly clock = new FakeClock();
  readonly locks = new FakeLocks();
  readonly hub = new FakeChannelHub();
  readonly local = new MemoryStorage();
  readonly session = new MemoryStorage();
  readonly toast = new FakeToast();
  readonly visibility = new FakeVisibility();
  readonly chart = new FakeChart();

  /** Replaces the browser, keeps the application (including the interceptor) real. */
  providers(): (Provider | EnvironmentProviders)[] {
    return [provideHttpClient(withInterceptors([authInterceptor])), ...this.browser()];
  }

  /** Only the replacements, for tests that start from the real application configuration. */
  browser(): (Provider | EnvironmentProviders)[] {
    return [
      provideHttpClientTesting(),
      { provide: CLOCK, useValue: this.clock },
      { provide: WEB_LOCKS, useValue: this.locks },
      { provide: BROADCAST_CHANNEL, useValue: this.hub.open },
      { provide: LOCAL_STORAGE, useValue: this.local },
      { provide: SESSION_STORAGE, useValue: this.session },
      { provide: ToastService, useValue: this.toast },
      { provide: PAGE_VISIBILITY, useValue: this.visibility },
      { provide: CHART_LOADER, useValue: this.chart.load },
    ];
  }
}

const LIFETIME_SECONDS = 900;
let serial = 0;

/** An unsigned token with the claims of the API. Every call returns a different one. */
export function accessToken(user = 'alice'): string {
  const encode = (value: unknown) => btoa(JSON.stringify(value)).replace(/=+$/, '').replace(/\+/g, '-').replace(/\//g, '_');
  const claims = { sub: user, email: `${user}@example.com`, platform_admin: false, iat: 1000, exp: 1000 + LIFETIME_SECONDS };
  return `${encode({ alg: 'none' })}.${encode({ ...claims, serial: ++serial })}.`;
}

export function session(token = accessToken()) {
  return { accessToken: token, tokenType: 'Bearer', expiresIn: LIFETIME_SECONDS };
}

export function problem(code: string, errors?: Record<string, { code: string; message: string }[]>) {
  return { code, title: 'x', detail: 'Server text that must never be shown.', errors };
}

/** Lets pending promises run. */
export async function settle(): Promise<void> {
  for (let i = 0; i < 5; i++) {
    await new Promise((resolve) => setTimeout(resolve));
  }
}

export const REJECTED = { status: 401, statusText: 'Unauthorized' };

export function organization(role = 'Owner', slug = 'acme') {
  return {
    id: `id-${slug}`,
    name: `Name ${slug}`,
    slug,
    role,
    planName: 'Free',
    plan: {
      name: 'Free',
      maxMonitors: 5,
      minIntervalSeconds: 300,
      rawRetentionDays: 7,
      maxChannels: 1,
      maxApiKeys: 1,
      maxStatusPages: 1,
    },
    createdAt: '2026-11-29T12:00:00Z',
  };
}

export function page<T>(...items: T[]) {
  return { items, page: 1, pageSize: 100, totalCount: items.length };
}

export function monitor(changes: Partial<MonitorDto> = {}): MonitorDto {
  return {
    id: 'm-1',
    name: 'API',
    url: 'https://example.com/',
    method: 'GET',
    headers: [],
    body: null,
    expectedStatus: '200-299',
    maxResponseMs: null,
    bodyContains: null,
    intervalSeconds: 300,
    timeoutSeconds: 10,
    failureThreshold: 3,
    recoveryThreshold: 2,
    isPaused: false,
    state: 'Unknown',
    lastCheckedAt: null,
    lastStatusCode: null,
    lastResponseMs: null,
    lastErrorType: null,
    createdAt: '2026-11-29T12:00:00Z',
    updatedAt: '2026-11-29T12:00:00Z',
    ...changes,
  };
}

export function monitorList(items: readonly MonitorDto[], totalCount = items.length) {
  const paused = items.filter((m) => m.isPaused).length;
  return { items, page: 1, pageSize: 20, totalCount, summary: { limit: 5, total: totalCount, paused, unknown: totalCount, up: 0, down: 0 } };
}

export function checkResult(changes: Partial<CheckResultDto> = {}): CheckResultDto {
  return {
    id: 1,
    checkedAt: '2026-11-29T12:00:00Z',
    success: true,
    statusCode: 200,
    responseMs: 25,
    errorType: null,
    errorMessage: null,
    ...changes,
  };
}

export function stats(changes: Partial<MonitorStatsDto> = {}): MonitorStatsDto {
  return {
    range: '1h',
    from: '2026-11-29T11:00:00Z',
    to: '2026-11-29T12:00:00Z',
    total: 0,
    failures: 0,
    uptimePercent: null,
    averageMs: null,
    minMs: null,
    maxMs: null,
    p95Ms: null,
    ...changes,
  };
}
