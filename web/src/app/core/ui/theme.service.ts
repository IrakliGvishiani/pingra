import { DOCUMENT, Injectable, effect, inject, signal } from '@angular/core';
import { LOCAL_STORAGE } from '../platform/tokens';

export type Theme = 'system' | 'light' | 'dark';

const KEY = 'pingra.theme';

/** The Material tokens use light-dark(), so choosing a theme means setting color-scheme. */
@Injectable({ providedIn: 'root' })
export class ThemeService {
  private readonly storage = inject(LOCAL_STORAGE);
  private readonly root = inject(DOCUMENT).documentElement;
  private readonly selected = signal<Theme>(parse(this.storage.getItem(KEY)));

  readonly theme = this.selected.asReadonly();

  constructor() {
    effect(() => {
      const theme = this.selected();
      this.root.style.colorScheme = theme === 'system' ? 'light dark' : theme;
    });
  }

  select(theme: Theme): void {
    this.storage.setItem(KEY, theme);
    this.selected.set(theme);
  }
}

function parse(value: string | null): Theme {
  return value === 'light' || value === 'dark' ? value : 'system';
}
