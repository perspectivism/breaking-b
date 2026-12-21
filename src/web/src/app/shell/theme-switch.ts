import { Component, inject, signal } from '@angular/core';
import { Theme, ThemeService } from '../core/theme';

/** System, Light or Dark, always in the header (DSN-01). */
@Component({
  selector: 'app-theme-switch',
  styleUrl: './theme-switch.scss',
  template: `
    <label for="theme" (pointerdown)="byPointer.set(true)">Theme</label>
    <select
      id="theme"
      [class.by-pointer]="byPointer()"
      [value]="theme.choice()"
      (pointerdown)="byPointer.set(true)"
      (keydown)="byPointer.set(false)"
      (blur)="byPointer.set(false)"
      (change)="choose($event)"
    >
      <option value="system">System</option>
      <option value="light">Light</option>
      <option value="dark">Dark</option>
    </select>
  `,
})
export class ThemeSwitch {
  protected readonly theme = inject(ThemeService);
  /**
   * Whether a mouse, pen or touch focused the list. Browsers show the focus ring on a list even after a click, unlike on
   * a button; it stays for keyboard use, as Focus Visible (WCAG 2.4.7) requires, and returns at the first key.
   */
  protected readonly byPointer = signal(false);

  protected choose(event: Event): void {
    this.theme.choose((event.target as HTMLSelectElement).value as Theme);
  }
}
