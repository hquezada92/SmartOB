import { Injectable, computed, signal } from '@angular/core';
import { EN_TRANSLATIONS } from './translations.en';
import { ES_TRANSLATIONS } from './translations.es';

export type Locale = 'en' | 'es';

export interface LocaleOption {
  code: Locale;
  nativeLabel: string;
}

export const SUPPORTED_LOCALES: readonly LocaleOption[] = [
  { code: 'en', nativeLabel: 'English' },
  { code: 'es', nativeLabel: 'Español' },
];

const LOCALE_KEY = 'smartob_locale';
const DICTIONARIES: Record<Locale, Record<string, string>> = {
  en: EN_TRANSLATIONS,
  es: ES_TRANSLATIONS,
};

@Injectable({ providedIn: 'root' })
export class I18nService {
  private readonly currentLocale = signal<Locale>(this.readInitial());
  readonly locale = this.currentLocale.asReadonly();
  readonly selectableLocales = computed(() =>
    SUPPORTED_LOCALES.filter((option) => option.code !== this.currentLocale()),
  );

  constructor() {
    if (typeof document !== 'undefined') {
      document.documentElement.lang = this.currentLocale();
    }
  }

  setLocale(locale: Locale): void {
    this.currentLocale.set(locale);
    if (typeof localStorage !== 'undefined') {
      localStorage.setItem(LOCALE_KEY, locale);
    }
    if (typeof document !== 'undefined') {
      document.documentElement.lang = locale;
    }
  }

  toggle(): void {
    this.setLocale(this.currentLocale() === 'en' ? 'es' : 'en');
  }

  translate(key: string): string {
    return DICTIONARIES[this.currentLocale()][key] ?? DICTIONARIES.en[key] ?? key;
  }

  private readInitial(): Locale {
    const saved = typeof localStorage !== 'undefined' ? localStorage.getItem(LOCALE_KEY) : null;
    if (saved === 'en' || saved === 'es') {
      return saved;
    }
    return 'en';
  }
}
