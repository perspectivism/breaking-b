import { DOCUMENT } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ThemeService, themeKey } from './theme';

describe('ThemeService (DSN-01)', () => {
  afterEach(() => {
    localStorage.clear();
    delete document.documentElement.dataset['theme'];
  });

  it('starts from the theme index.html applied before the page drew', () => {
    document.documentElement.dataset['theme'] = 'dark';
    expect(TestBed.inject(ThemeService).choice()).toBe('dark');
  });

  it('saves a chosen theme and applies it at once', () => {
    const theme = TestBed.inject(ThemeService);
    theme.choose('light');
    expect(TestBed.inject(DOCUMENT).documentElement.dataset['theme']).toBe('light');
    expect(localStorage.getItem(themeKey)).toBe('light');
  });

  it('forgets the choice for System, which follows the operating system', () => {
    const theme = TestBed.inject(ThemeService);
    theme.choose('dark');
    theme.choose('system');
    expect(document.documentElement.dataset['theme']).toBeUndefined();
    expect(localStorage.getItem(themeKey)).toBeNull();
  });
});
