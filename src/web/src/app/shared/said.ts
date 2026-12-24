import { signal } from '@angular/core';

/**
 * What the last action on a page said, kept with the place it was taken, so each place shows its own message beside
 * the button that caused it (DSN-09, ADR 0063). Each place keeps one empty status line, which screen readers announce
 * when it fills. With `keep`, a message stays until its own place says something else, so nothing on the page moves up as
 * another action starts.
 */
export class Said {
  private readonly texts = signal<ReadonlyMap<string, string>>(new Map());

  constructor(private readonly keep = false) {}

  /** The message for this place, or nothing. */
  at(place: string): string {
    return this.texts().get(place) ?? '';
  }

  set(place: string, text: string): void {
    this.texts.update((texts) => new Map([...(this.keep ? texts : []), [place, text]]));
  }
}
