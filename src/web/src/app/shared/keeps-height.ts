import { DestroyRef, Directive, effect, ElementRef, inject, input } from '@angular/core';

/**
 * Keeps a block as high as it has been while its key stays the same, so an answer that leaves shorter text in it moves
 * nothing around it (RES-06). The browser's own scroll anchoring hides such a move only in some browsers. No key, a new
 * key or another width lets the block take the height of what is in it.
 */
@Directive({ selector: '[appKeepsHeight]' })
export class KeepsHeight {
  readonly key = input.required<string | null>({ alias: 'appKeepsHeight' });

  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
  private width = 0;

  constructor() {
    effect(() => {
      this.key();
      this.host.style.minHeight = '';
      this.keep();
    });
    if (typeof ResizeObserver === 'function') {
      const observer = new ResizeObserver(() => {
        this.keep();
      });
      observer.observe(this.host);
      inject(DestroyRef).onDestroy(() => {
        observer.disconnect();
      });
    }
  }

  private keep(): void {
    if (this.key() === null) {
      return;
    }
    const width = this.host.offsetWidth;
    if (width !== this.width) {
      this.width = width;
      this.host.style.minHeight = '';
    }
    const height = this.host.getBoundingClientRect().height;
    if (height > (parseFloat(this.host.style.minHeight) || 0)) {
      this.host.style.minHeight = `${String(height)}px`;
    }
  }
}
