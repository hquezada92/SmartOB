import { TestBed } from '@angular/core/testing';
import { I18nService } from './i18n.service';

describe('I18nService', () => {
  beforeEach(() => {
    localStorage.clear();
  });

  it('translates EN and ES keys and exposes only unselected languages', () => {
    const i18n = TestBed.inject(I18nService);
    expect(i18n.locale()).toBe('en');
    expect(i18n.selectableLocales().map((l) => l.code)).toEqual(['es']);
    expect(i18n.translate('orders.title')).toBe('Orders');

    i18n.toggle();
    expect(i18n.locale()).toBe('es');
    expect(i18n.selectableLocales().map((l) => l.code)).toEqual(['en']);
    expect(i18n.translate('orders.title')).toBe('Órdenes');
    expect(i18n.translate('unknown.key')).toBe('unknown.key');
  });
});
