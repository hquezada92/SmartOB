import { Injectable, computed, effect, signal } from '@angular/core';

export type ThemeMode = 'light' | 'dark';

export const SUPPORTED_THEMES: readonly ThemeMode[] = ['light', 'dark'];

const THEME_KEY = 'smartob_theme';

@Injectable({ providedIn: 'root' })
export class ThemeService {
  private readonly mode = signal<ThemeMode>(this.readInitial());
  readonly theme = this.mode.asReadonly();
  readonly selectableThemes = computed(() =>
    SUPPORTED_THEMES.filter((candidate) => candidate !== this.mode()),
  );

  constructor() {
    effect(() => {
      const current = this.mode();
      if (typeof document !== 'undefined') {
        document.documentElement.setAttribute('data-theme', current);
        const meta = document.querySelector('meta[name="theme-color"]');
        if (meta) {
          meta.setAttribute('content', current === 'dark' ? '#101417' : '#F4F5F2');
        }
      }
      if (typeof localStorage !== 'undefined') {
        localStorage.setItem(THEME_KEY, current);
      }
    });
  }

  setTheme(mode: ThemeMode): void {
    this.mode.set(mode);
  }

  toggle(): void {
    this.mode.update((m) => (m === 'light' ? 'dark' : 'light'));
  }

  private readInitial(): ThemeMode {
    const saved = typeof localStorage !== 'undefined' ? localStorage.getItem(THEME_KEY) : null;
    if (saved === 'light' || saved === 'dark') {
      return saved;
    }
    return 'light';
  }
}
