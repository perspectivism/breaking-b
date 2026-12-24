/** What takes the focus for an element: a row's heading leaves it to its summary, whose keys open and close the row. */
export function focusable(element: HTMLElement): HTMLElement {
  return element.closest('summary') ?? element;
}

/**
 * Moves focus to an element once what an action changed is drawn, when the control that had it is gone: a keyboard or a
 * screen reader otherwise starts again from the top of the page. The first of the elements that is there takes it.
 */
export function focusLater(...ids: readonly string[]): void {
  // Two turns: the change may be made, and so its drawing asked for, only after this call.
  setTimeout(() => {
    setTimeout(() => {
      const active = document.activeElement;
      if (active !== null && active !== document.body) {
        return;
      }
      const target = ids.map((id) => document.getElementById(id)).find((e) => e !== null);
      // The page itself is as tall as the page: scrolling to it would take the header out of view.
      if (target) {
        focusable(target).focus({ preventScroll: target.id === 'main' });
      }
    });
  });
}

/** Goes to the top of the page and to its heading, once the next page of steps is drawn: it reads from its start. */
export function startAt(heading: string): void {
  setTimeout(() => {
    setTimeout(() => {
      window.scrollTo(0, 0);
      document.getElementById(heading)?.focus({ preventScroll: true });
    });
  });
}
