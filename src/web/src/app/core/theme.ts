import { DOCUMENT, Injectable, inject, signal } from '@angular/core';

export type Theme = 'system' | 'light' | 'dark';

/** The key index.html reads before the page draws, so no theme flashes (DSN-01). */
export const themeKey = 'breakingb.theme';

/** The theme choice, saved in this browser; System follows the operating system. */
@Injectable({ providedIn: 'root' })
export class ThemeService {
  private readonly root = inject(DOCUMENT).documentElement;
  readonly choice = signal<Theme>(this.saved());

  choose(theme: Theme): void {
    this.choice.set(theme);
    if (theme === 'system') {
      delete this.root.dataset['theme'];
    } else {
      this.root.dataset['theme'] = theme;
    }
    try {
      if (theme === 'system') {
        localStorage.removeItem(themeKey);
      } else {
        localStorage.setItem(themeKey, theme);
      }
    } catch {
      // Storage unavailable: the choice lasts for this page.
    }
  }

  private saved(): Theme {
    const theme = this.root.dataset['theme'];
    return theme === 'light' || theme === 'dark' ? theme : 'system';
  }
}
