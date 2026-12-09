/** Undo and redo over whole values, kept in page memory only (WS-07). */
export interface History<T> {
  readonly past: readonly T[];
  readonly present: T;
  readonly future: readonly T[];
}

/** Enough for a long session; the oldest steps go first. */
export const mostSteps = 200;

export function start<T>(present: T): History<T> {
  return { past: [], present, future: [] };
}

/** Records a new value; redo is no longer possible. An unchanged value records nothing. */
export function record<T>(history: History<T>, next: T): History<T> {
  if (next === history.present) {
    return history;
  }
  return {
    past: [...history.past, history.present].slice(-mostSteps),
    present: next,
    future: [],
  };
}

export function undo<T>(history: History<T>): History<T> {
  if (history.past.length === 0) {
    return history;
  }
  return {
    past: history.past.slice(0, -1),
    present: history.past[history.past.length - 1],
    future: [history.present, ...history.future],
  };
}

export function redo<T>(history: History<T>): History<T> {
  if (history.future.length === 0) {
    return history;
  }
  return {
    past: [...history.past, history.present],
    present: history.future[0],
    future: history.future.slice(1),
  };
}
