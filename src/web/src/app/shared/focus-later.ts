/**
 * Moves focus to an element once what an action changed is drawn, when the control that had it is gone: a keyboard or a
 * screen reader otherwise starts again from the top of the page. The first of the elements that is there takes it.
 */
export function focusLater(...ids: readonly string[]): void {
  setTimeout(() => {
    const active = document.activeElement;
    if (active !== null && active !== document.body) {
      return;
    }
    const target = ids.map((id) => document.getElementById(id)).find((e) => e !== null);
    target?.focus();
  });
}
