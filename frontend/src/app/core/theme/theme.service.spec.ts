import { TestBed } from '@angular/core/testing';
import { ThemeService } from './theme.service';

describe('ThemeService', () => {
  beforeEach(() => {
    localStorage.clear();
  });

  it('toggles between light and dark themes and exposes only unselected options', () => {
    const service = TestBed.inject(ThemeService);
    expect(service.theme()).toBe('light');
    expect(service.selectableThemes()).toEqual(['dark']);

    service.setTheme('dark');
    expect(service.theme()).toBe('dark');
    expect(service.selectableThemes()).toEqual(['light']);

    service.toggle();
    expect(service.theme()).toBe('light');
  });
});
