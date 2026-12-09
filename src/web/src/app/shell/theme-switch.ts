import { Component, inject } from '@angular/core';
import { Theme, ThemeService } from '../core/theme';

/** System, Light or Dark, always in the header (DSN-01). */
@Component({
  selector: 'app-theme-switch',
  styleUrl: './theme-switch.scss',
  template: `
    <label for="theme">Theme</label>
    <select id="theme" [value]="theme.choice()" (change)="choose($event)">
      <option value="system">System</option>
      <option value="light">Light</option>
      <option value="dark">Dark</option>
    </select>
  `,
})
export class ThemeSwitch {
  protected readonly theme = inject(ThemeService);

  protected choose(event: Event): void {
    this.theme.choose((event.target as HTMLSelectElement).value as Theme);
  }
}
