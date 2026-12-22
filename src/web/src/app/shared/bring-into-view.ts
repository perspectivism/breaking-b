/**
 * When the page moves by itself, a second press of the pointer at the same spot, such as the second click of a double
 * click or a quick second tap, would land on whatever moved under it. Such a press, within a moment and close to the
 * press that moved the page, does nothing (DSN-09). Held keys repeat no button.
 */
const moment = 500;
const near = 24;

let lastPress: { x: number; y: number; at: number } | null = null;
let moved: { x: number; y: number; at: number } | null = null;

function stale(event: MouseEvent): boolean {
  // A click from a key or a script has no pointer behind it (detail 0) and is never stale.
  return (
    !(event.type.endsWith('click') && event.detail === 0) &&
    !!moved &&
    performance.now() - moved.at < moment &&
    Math.abs(event.clientX - moved.x) < near &&
    Math.abs(event.clientY - moved.y) < near
  );
}

function swallow(event: MouseEvent): void {
  if (stale(event)) {
    event.preventDefault();
    event.stopImmediatePropagation();
  }
}

if (typeof document !== 'undefined') {
  document.addEventListener(
    'pointerdown',
    (event) => {
      if (!stale(event)) {
        lastPress = { x: event.clientX, y: event.clientY, at: performance.now() };
      }
    },
    true,
  );
  for (const type of ['mousedown', 'mouseup', 'click', 'dblclick'] as const) {
    document.addEventListener(type, swallow, true);
  }
  document.addEventListener(
    'keydown',
    (event) => {
      const button = event.target instanceof Element && event.target.closest('button, summary');
      if (event.repeat && button && (event.key === 'Enter' || event.key === ' ')) {
        event.preventDefault();
      }
    },
    true,
  );
}

/** Says the page just moved by itself: a press at the spot of the last one, in the next moment, does nothing. */
export function pageMoved(): void {
  const at = performance.now();
  moved = lastPress && at - lastPress.at < 5000 ? { x: lastPress.x, y: lastPress.y, at } : null;
}

/** Moves focus to an element and brings it into view, as a step or a result asks. */
export function bringIntoView(
  target: HTMLElement | null | undefined,
  block: ScrollLogicalPosition = 'center',
): void {
  if (!target) {
    return;
  }
  target.focus({ preventScroll: true });
  target.scrollIntoView({ block });
  pageMoved();
}
