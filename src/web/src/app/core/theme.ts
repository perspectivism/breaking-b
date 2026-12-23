import { DOCUMENT, Injectable, computed, inject, signal } from '@angular/core';

export type Theme = 'system' | 'light' | 'dark';

/** The key index.html reads before the page draws, so no theme flashes (DSN-01). */
export const themeKey = 'breakingb.theme';

/** What the operating system asks for, where the browser can say. */
function darkQuery(view: Window | null): MediaQueryList | null {
  return view && 'matchMedia' in view ? view.matchMedia('(prefers-color-scheme: dark)') : null;
}

/** The theme choice, saved in this browser; System follows the operating system. */
@Injectable({ providedIn: 'root' })
export class ThemeService {
  private readonly root = inject(DOCUMENT).documentElement;
  private readonly system = darkQuery(inject(DOCUMENT).defaultView);
  private readonly systemDark = signal(this.system?.matches ?? false);
  readonly choice = signal<Theme>(this.saved());
  /** Whether the page is dark now, chosen or as the operating system asks. */
  readonly dark = computed(() =>
    this.choice() === 'system' ? this.systemDark() : this.choice() === 'dark',
  );

  constructor() {
    this.system?.addEventListener('change', (event) => {
      this.systemDark.set(event.matches);
    });
  }

  /** The other theme; back to following the operating system when that is what it asks for. */
  toggle(): void {
    const dark = !this.dark();
    this.choose(dark === this.systemDark() ? 'system' : dark ? 'dark' : 'light');
  }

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
