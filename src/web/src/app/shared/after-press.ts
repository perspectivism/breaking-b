/**
 * Runs something that can move the page once the press under way has ended. Leaving a field by pressing a button shows
 * the field's error while the button is still held; the button then moves from under the pointer and the press is lost.
 */
let pressing = false;

if (typeof document !== 'undefined') {
  document.addEventListener(
    'pointerdown',
    () => {
      pressing = true;
    },
    true,
  );
  for (const type of ['pointerup', 'pointercancel'] as const) {
    document.addEventListener(
      type,
      () => {
        pressing = false;
      },
      true,
    );
  }
}

export function afterPress(action: () => void): void {
  if (!pressing) {
    action();
    return;
  }
  const ends = ['pointerup', 'pointercancel'] as const;
  const end = (): void => {
    for (const type of ends) {
      document.removeEventListener(type, end, true);
    }
    // The click comes right after the pointer goes up, before any timer.
    setTimeout(action);
  };
  for (const type of ends) {
    document.addEventListener(type, end, true);
  }
}
