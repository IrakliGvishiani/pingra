import { EnvironmentProviders, Provider } from '@angular/core';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { ChannelDto, CheckResultDto, DeliveryDto, IncidentListItemDto, MonitorDto, MonitorStatsDto } from '../app/core/api/models';
import { authInterceptor } from '../app/core/auth/auth.interceptor';
import { ToastService } from '../app/core/ui/toast.service';
import { CHART_LOADER, ChartBand, ChartFactory, ChartPoint } from '../app/core/platform/chart';
import {
  BROADCAST_CHANNEL,
  CLIPBOARD,
  CLOCK,
  Channel,
  Clipboard,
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

export class FakeClipboard implements Clipboard {
  allowed = true;
  text = '';

  async write(text: string): Promise<boolean> {
    if (this.allowed) {
      this.text = text;
    }
    return this.allowed;
  }
}

/** Remembers what would be drawn. */
export class FakeChart {
  loads = 0;
  destroyed = 0;
  fails = false;
  points: readonly ChartPoint[] = [];
  bands: readonly ChartBand[] = [];

  load = async (): Promise<ChartFactory> => {
    this.loads++;
    if (this.fails) {
      throw new Error('not loaded');
    }
    return () => ({ update: (points, bands = []) => {
      this.points = points;
      this.bands = bands;
    }, destroy: () => this.destroyed++ });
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
  readonly clipboard = new FakeClipboard();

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
      { provide: CLIPBOARD, useValue: this.clipboard },
      { provide: CHART_LOADER, useValue: this.chart.load },
    ];
  }
}

const LIFETIME_SECONDS = 900;
let serial = 0;

/** An unsigned token with the claims of the API. Every call returns a different one. */
export function accessToken(user = 'alice', platformAdmin = false): string {
  const encode = (value: unknown) => btoa(JSON.stringify(value)).replace(/=+$/, '').replace(/\+/g, '-').replace(/\//g, '_');
  const claims = { sub: user, email: `${user}@example.com`, platform_admin: platformAdmin, iat: 1000, exp: 1000 + LIFETIME_SECONDS };
  return `${encode({ alg: 'none' })}.${encode({ ...claims, serial: ++serial })}.`;
}

export function session(token = accessToken()) {
  return { accessToken: token, tokenType: 'Bearer', expiresIn: LIFETIME_SECONDS };
}

export function problem(code: string, errors?: Record<string, { code: string; message: string }[]>) {
  return { code, title: 'x', detail: 'Server text that must never be shown.', errors };
}

/** The text of an element as it reads: neighbours are separated, also where the template has no space between them. */
export function words(element: Element | null): string {
  const texts: string[] = [];
  if (element !== null) {
    const walker = document.createTreeWalker(element, NodeFilter.SHOW_TEXT);
    while (walker.nextNode()) {
      texts.push(walker.currentNode.textContent ?? '');
    }
  }
  return texts.join(' ').replace(/\s+/g, ' ').trim();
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
    openIncidentId: null,
    needsSecretReentry: false,
    createdAt: '2026-11-29T12:00:00Z',
    updatedAt: '2026-11-29T12:00:00Z',
    ...changes,
  };
}

export function monitorList(items: readonly MonitorDto[], totalCount = items.length) {
  const paused = items.filter((m) => m.isPaused).length;
  return { items, page: 1, pageSize: 20, totalCount, summary: { limit: 5, total: totalCount, paused, unknown: totalCount, up: 0, down: 0, needsSecretReentry: items.filter((m) => m.needsSecretReentry).length } };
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

export function incident(changes: Partial<IncidentListItemDto> = {}): IncidentListItemDto {
  return {
    id: '019ad0a8-0000-7000-8000-0000000000a1',
    monitorId: '019ad0a8-0000-7000-8000-000000000001',
    monitorName: 'API',
    status: 'Open',
    startedAt: '2026-11-29T11:56:40Z',
    resolvedAt: null,
    resolvedReason: null,
    cause: 'UnexpectedStatus',
    lastStatusCode: 503,
    failedChecks: 2,
    ...changes,
  };
}

export function delivery(changes: Partial<DeliveryDto> = {}): DeliveryDto {
  return {
    id: 'd-1',
    channelId: 'c-1',
    channelName: 'Hook',
    channelType: 'Webhook',
    event: 'Opened',
    status: 'Sent',
    attempts: 1,
    createdAt: '2026-11-29T12:00:00Z',
    nextAttemptAt: null,
    sentAt: '2026-11-29T12:00:01Z',
    lastError: null,
    ...changes,
  };
}

export function channel(changes: Partial<ChannelDto> = {}): ChannelDto {
  return {
    id: 'c-1',
    type: 'Webhook',
    name: 'Hook',
    target: 'https://hooks.example.com/…',
    isTargetMasked: true,
    hasSecret: true,
    isEnabled: true,
    scope: 'AllMonitors',
    monitorIds: [],
    lastTest: null,
    createdAt: '2026-11-29T12:00:00Z',
    updatedAt: '2026-11-29T12:00:00Z',
    ...changes,
  };
}
