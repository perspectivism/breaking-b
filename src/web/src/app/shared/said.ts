import { signal } from '@angular/core';

/**
 * What the last action on a page said, kept with the place it was taken, so each place shows its own message beside
 * the button that caused it (DSN-09, ADR 0063). Each place keeps one empty status line, which screen readers announce
 * when it fills.
 */
export class Said {
  private readonly last = signal<{ readonly at: string; readonly text: string } | null>(null);

  /** The message for this place, or nothing when the last action was elsewhere. */
  at(place: string): string {
    const last = this.last();
    return last?.at === place ? last.text : '';
  }

  set(place: string, text: string): void {
    this.last.set({ at: place, text });
  }
}
