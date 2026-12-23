import { DOCUMENT, DestroyRef, type Signal, inject, signal } from '@angular/core';

/** Whether the window is too narrow for columns side by side (RESP-01): one definition, as the stylesheets have it. */
export function narrowWindow(): Signal<boolean> {
  const narrow = signal(false);
  const query = inject(DOCUMENT).defaultView?.matchMedia('(width < 60rem)');
  if (query) {
    narrow.set(query.matches);
    const changed = (e: MediaQueryListEvent): void => {
      narrow.set(e.matches);
    };
    query.addEventListener('change', changed);
    inject(DestroyRef).onDestroy(() => {
      query.removeEventListener('change', changed);
    });
  }
  return narrow.asReadonly();
}
