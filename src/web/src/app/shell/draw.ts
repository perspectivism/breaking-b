import { DOCUMENT, Injector, afterNextRender, inject } from '@angular/core';

/**
 * Shows a screen once it is whole. The router creates it first and fills it a moment later, and a browser that paints
 * in between would show it without its lists and conditional parts, then move everything after them (DSN-03, DSN-04).
 * Both steps stay short tasks of their own, so nothing the person does waits on them together.
 */
export function drawWhole(): () => void {
  const document = inject(DOCUMENT);
  const injector = inject(Injector);
  return () => {
    const main = document.getElementById('main');
    main?.classList.add('drawing');
    afterNextRender(
      () => {
        main?.classList.remove('drawing');
      },
      { injector },
    );
  };
}
