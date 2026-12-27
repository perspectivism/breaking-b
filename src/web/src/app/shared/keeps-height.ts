import { afterRenderEffect, DestroyRef, Directive, ElementRef, inject, input } from '@angular/core';

/**
 * Keeps a block as high as it has been while its key stays the same, so an answer that leaves shorter text in it moves
 * nothing around it (RES-06). The browser's own scroll anchoring hides such a move only in some browsers. No key, a new
 * key or a page of another width lets the block take the height of what is in it.
 */
@Directive({ selector: '[appKeepsHeight]' })
export class KeepsHeight {
  readonly key = input.required<string | null>({ alias: 'appKeepsHeight' });

  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
  private readonly page = this.host.ownerDocument.documentElement;
  private width = 0;
  private frame = 0;

  constructor() {
    // Once what goes with the new key is on the page: measured before, the block would keep the height of the old.
    afterRenderEffect(() => {
      this.key();
      this.host.style.minHeight = '';
      this.keep();
    });
    if (typeof ResizeObserver === 'function') {
      const observer = new ResizeObserver(() => {
        if (this.page.clientWidth === this.width) {
          this.keep();
          return;
        }
        this.width = this.page.clientWidth;
        // In the next frame, when the page has its layout for the new width.
        cancelAnimationFrame(this.frame);
        this.frame = requestAnimationFrame(() => {
          this.host.style.minHeight = '';
          this.keep();
        });
      });
      this.width = this.page.clientWidth;
      observer.observe(this.page);
      observer.observe(this.host);
      inject(DestroyRef).onDestroy(() => {
        cancelAnimationFrame(this.frame);
        observer.disconnect();
      });
    }
  }

  private keep(): void {
    if (this.key() === null) {
      return;
    }
    const height = this.host.getBoundingClientRect().height;
    if (height > (parseFloat(this.host.style.minHeight) || 0)) {
      this.host.style.minHeight = `${String(height)}px`;
    }
  }
}
