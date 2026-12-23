import { Component, DOCUMENT, inject, signal } from '@angular/core';
import { visibleBottom } from '../shared/bring-into-view';

/** The room under the button, in pixels. */
const gap = 16;

/**
 * Back to top (DSN-03): shown once the page is scrolled past its first screen. It stands above the claim's panel where
 * that lies along the bottom, and under it if the panel grows, so it never covers the claim's main button (WS-09).
 */
@Component({
  selector: 'app-to-top',
  host: { '(window:scroll)': 'scrolled()' },
  styles: `
    button {
      position: fixed;
      z-index: 0;
      inset-inline-end: var(--space-5);
      border: 1px solid var(--color-line);
      border-radius: 50%;
      background: var(--color-surface);
      box-shadow: var(--shadow-card);
      animation: enter var(--motion-large) var(--motion-easing);
    }
  `,
  template: `
    @if (shown()) {
      <button
        type="button"
        class="icon"
        aria-label="Back to top"
        title="Back to top"
        [style.inset-block-end.px]="bottom()"
        (click)="top()"
      >
        <svg viewBox="0 0 24 24" aria-hidden="true"><path d="M12 19V5M6 11l6-6 6 6" /></svg>
      </button>
    }
  `,
})
export class ToTop {
  private readonly document = inject(DOCUMENT);
  private readonly window = this.document.defaultView;
  protected readonly shown = signal(false);

  protected readonly bottom = signal(gap);

  protected scrolled(): void {
    this.bottom.set((this.window?.innerHeight ?? 0) - visibleBottom() + gap);
    this.shown.set((this.window?.scrollY ?? 0) > (this.window?.innerHeight ?? 0));
  }

  /** Focus goes to the start of the page too, so the keyboard continues from there. */
  protected top(): void {
    const still = this.window?.matchMedia('(prefers-reduced-motion: reduce)').matches ?? true;
    this.document.getElementById('main')?.focus({ preventScroll: true });
    this.window?.scrollTo({ top: 0, behavior: still ? 'auto' : 'smooth' });
  }
}
