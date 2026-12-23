/**
 * Runs something that can move the page once the press under way has ended. Leaving a field by pressing a button shows
 * the field's error while the button is still held; the button then moves from under the pointer and the press is lost.
 */
let pressing = false;
let waiting: (() => void)[] = [];

/** The press is over, or its end will never be told: a menu took the pointer, or the person left the window. */
function end(): void {
  pressing = false;
  const actions = waiting;
  waiting = [];
  if (actions.length > 0) {
    // The click comes right after the pointer goes up, before any timer.
    setTimeout(() => {
      for (const action of actions) {
        action();
      }
    });
  }
}

if (typeof document !== 'undefined') {
  document.addEventListener(
    'pointerdown',
    (event) => {
      pressing = event.isPrimary && event.button === 0;
    },
    true,
  );
  for (const type of ['pointerup', 'pointercancel', 'contextmenu', 'visibilitychange'] as const) {
    document.addEventListener(type, end, true);
  }
  window.addEventListener('blur', end);
}

export function afterPress(action: () => void): void {
  if (pressing) {
    waiting.push(action);
  } else {
    action();
  }
}
