import { Component, DOCUMENT, DestroyRef, inject, signal } from '@angular/core';
import { visibleBottom } from '../shared/bring-into-view';

/** The room under the button, in pixels. */
const gap = 16;
/** Its width and height, and its distance from the edge, in pixels (--control-size, --space-5). */
const size = 44;
const inset = 24;

/**
 * Back to top (DSN-03): shown once the page is scrolled past its first screen. It stands above the claim's panel where
 * that lies along the bottom, and under it if the panel grows, so it never covers the claim's main button (WS-09).
 */
@Component({
  selector: 'app-to-top',
  host: {
    '(window:scroll)': 'scrolled()',
    '(window:scrollend)': 'scrolled()',
    '(document:focusin)': 'scrolled()',
  },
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

  constructor() {
    // A page that grows or shrinks moves the claim's panel without a scroll, such as when a line is added.
    if (typeof ResizeObserver === 'function') {
      const size = new ResizeObserver(() => {
        this.scrolled();
      });
      size.observe(this.document.body);
      inject(DestroyRef).onDestroy(() => {
        size.disconnect();
      });
    }
  }

  protected scrolled(): void {
    this.shown.set((this.window?.scrollY ?? 0) > (this.window?.innerHeight ?? 0));
    if (this.shown()) {
      this.bottom.set(this.clear((this.window?.innerHeight ?? 0) - visibleBottom() + gap));
    }
  }

  /** The lowest place for the button, from this one up, where it lies on no other control; its own place where there is none. */
  private clear(from: number): number {
    const { innerHeight = 0 } = this.window ?? {};
    // Without the scroll bar, whose room the button keeps clear of.
    const width = this.document.documentElement.clientWidth;
    const taken = (bottom: number) =>
      [0, 0.5, 1].some((x) =>
        [0, 0.25, 0.5, 0.75, 1].some((y) =>
          this.document
            .elementsFromPoint(width - inset - x * size, innerHeight - bottom - y * size)
            .some((e) => {
              const control = e.closest('a, button, input, label, select, summary, textarea');
              return control !== null && control.closest('app-to-top') === null;
            }),
        ),
      );
    for (let bottom = from; bottom < innerHeight * 0.75; bottom += 8) {
      if (!taken(bottom)) {
        return bottom;
      }
    }
    return from;
  }

  /** Focus goes to the start of the page too, so the keyboard continues from there. */
  protected top(): void {
    const still = this.window?.matchMedia('(prefers-reduced-motion: reduce)').matches ?? true;
    this.document.getElementById('main')?.focus({ preventScroll: true });
    this.window?.scrollTo({ top: 0, behavior: still ? 'auto' : 'smooth' });
  }
}
