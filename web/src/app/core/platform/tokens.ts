import { InjectionToken } from '@angular/core';

/**
 * Boundaries to the browser. Everything that is not deterministic or not available in a test goes through one of
 * these tokens, so that tests replace the boundary and not the code under test.
 */

export interface Clock {
  now(): Date;
  /** Runs the callback once after the delay and returns a function that cancels it. */
  schedule(callback: () => void, delayMs: number): () => void;
}

export const CLOCK = new InjectionToken<Clock>('Clock', {
  providedIn: 'root',
  factory: () => ({
    now: () => new Date(),
    schedule: (callback, delayMs) => {
      const id = setTimeout(callback, delayMs);
      return () => clearTimeout(id);
    },
  }),
});

export type KeyValueStorage = Pick<Storage, 'getItem' | 'setItem' | 'removeItem'>;

/** Storage can be blocked by the browser. Nothing in Pingra depends on it, so failures are ignored. */
function safeStorage(open: () => Storage): KeyValueStorage {
  const attempt = <T>(action: (storage: Storage) => T, fallback: T): T => {
    try {
      return action(open());
    } catch {
      return fallback;
    }
  };
  return {
    getItem: (key) => attempt((s) => s.getItem(key), null),
    setItem: (key, value) => attempt((s) => s.setItem(key, value), undefined),
    removeItem: (key) => attempt((s) => s.removeItem(key), undefined),
  };
}

/** Preferences only (theme, last organization). Never tokens. */
export const LOCAL_STORAGE = new InjectionToken<KeyValueStorage>('LocalStorage', {
  providedIn: 'root',
  factory: () => safeStorage(() => localStorage),
});

/** Only for the pending invitation token. Never access or refresh tokens. */
export const SESSION_STORAGE = new InjectionToken<KeyValueStorage>('SessionStorage', {
  providedIn: 'root',
  factory: () => safeStorage(() => sessionStorage),
});

export interface Locks {
  request<T>(name: string, callback: () => Promise<T>): Promise<T>;
}

/** Null where the Web Locks API is missing (old browsers, insecure contexts). */
export const WEB_LOCKS = new InjectionToken<Locks | null>('WebLocks', {
  providedIn: 'root',
  factory: () => {
    const locks = navigator.locks as LockManager | undefined;
    return locks
      ? { request: async <T>(name: string, callback: () => Promise<T>) => (await locks.request(name, callback)) as T }
      : null;
  },
});

export interface Channel {
  post(message: string): void;
  listen(listener: (message: unknown) => void): void;
}

/** Opens a channel to the other tabs of this origin, or returns null where BroadcastChannel is missing. */
export const BROADCAST_CHANNEL = new InjectionToken<(name: string) => Channel | null>('BroadcastChannel', {
  providedIn: 'root',
  factory: () => (name) => {
    if (typeof BroadcastChannel === 'undefined') {
      return null;
    }

    const channel = new BroadcastChannel(name);
    return {
      post: (message) => channel.postMessage(message),
      listen: (listener) => channel.addEventListener('message', (event) => listener(event.data)),
    };
  },
});

export interface PageVisibility {
  visible(): boolean;
  /** Calls back when the tab is shown or hidden, and returns a function that ends it. */
  onChange(listener: () => void): () => void;
}

export const PAGE_VISIBILITY = new InjectionToken<PageVisibility>('PageVisibility', {
  providedIn: 'root',
  factory: () => ({
    visible: () => document.visibilityState === 'visible',
    onChange: (listener) => {
      document.addEventListener('visibilitychange', listener);
      return () => document.removeEventListener('visibilitychange', listener);
    },
  }),
});

export interface Clipboard {
  /** False when the browser does not allow it (no permission, insecure context). */
  write(text: string): Promise<boolean>;
}

export const CLIPBOARD = new InjectionToken<Clipboard>('Clipboard', {
  providedIn: 'root',
  factory: () => ({
    write: async (text) => {
      try {
        await navigator.clipboard.writeText(text);
        return true;
      } catch {
        return false;
      }
    },
  }),
});
