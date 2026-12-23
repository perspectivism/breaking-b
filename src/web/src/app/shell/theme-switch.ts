import { Component, computed, inject } from '@angular/core';
import { ThemeService } from '../core/theme';

/** The light and dark switch, in the header (DSN-01): the page follows the operating system until it is used. */
@Component({
  selector: 'app-theme-switch',
  template: `
    <button
      type="button"
      class="icon"
      [attr.aria-label]="label()"
      [title]="label()"
      (click)="theme.toggle()"
    >
      <svg viewBox="0 0 24 24" aria-hidden="true">
        @if (theme.dark()) {
          <circle cx="12" cy="12" r="4" />
          <path
            d="M12 3v2M12 19v2M3 12h2M19 12h2M5.6 5.6 7 7M17 17l1.4 1.4M18.4 5.6 17 7M7 17l-1.4 1.4"
          />
        } @else {
          <path d="M20 14.5A8.5 8.5 0 0 1 9.5 4 8.5 8.5 0 1 0 20 14.5Z" />
        }
      </svg>
    </button>
  `,
})
export class ThemeSwitch {
  protected readonly theme = inject(ThemeService);
  protected readonly label = computed(() =>
    this.theme.dark() ? 'Use the light theme' : 'Use the dark theme',
  );
}
