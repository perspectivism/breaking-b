/**
 * When the page moves by itself, a second press of the pointer at the same spot, such as the second click of a double
 * click or a quick second tap, would land on whatever moved under it. Such a press, within a moment, close to the press
 * that moved the page and on something other than what that press was on, does nothing (DSN-09). A press on a
 * neighbouring control, a hand's breadth away, acts. Held keys repeat no button.
 */
const moment = 500;
const near = 10;

let lastPress: { x: number; y: number; at: number; on: EventTarget | null } | null = null;
let moved: { x: number; y: number; at: number; on: EventTarget | null; hold: number } | null = null;

/** The control a press is on, so a press anywhere on the same button counts as the same. */
function control(target: EventTarget | null): EventTarget | null {
  return target instanceof Element
    ? (target.closest('button, a, summary, input, select, label') ?? target)
    : target;
}

function stale(event: MouseEvent): boolean {
  // A click from a key or a script has no pointer behind it (detail 0) and is never stale.
  return (
    !(event.type.endsWith('click') && event.detail === 0) &&
    !!moved &&
    performance.now() - moved.at < moved.hold &&
    Math.abs(event.clientX - moved.x) < near &&
    Math.abs(event.clientY - moved.y) < near &&
    control(event.target) !== moved.on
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
        lastPress = {
          x: event.clientX,
          y: event.clientY,
          at: performance.now(),
          on: control(event.target),
        };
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

/**
 * Says the page just moved by itself: a press at the spot of the last one, in the next moment, does nothing. A shorter
 * hold suits a control put under the pointer on purpose, so steady presses there act at double-click speed.
 */
export function pageMoved(hold = moment): void {
  const at = performance.now();
  moved = lastPress && at - lastPress.at < 5000 ? { ...lastPress, at, hold } : null;
}

/** Where the part of the window a person can see ends: above the claim's panel where it lies along the bottom (WS-09). */
export function visibleBottom(): number {
  const panel = document.querySelector('app-price-panel');
  const box = panel?.getBoundingClientRect();
  // Once the claim is scrolled past, the panel has left with it and covers nothing.
  const along =
    panel &&
    box &&
    getComputedStyle(panel).top === 'auto' &&
    box.top > 0 &&
    box.top < window.innerHeight &&
    box.bottom > window.innerHeight - 24;
  // So does a bar that keeps Save in view.
  const save = document.querySelector('.save-bar')?.getBoundingClientRect();
  const saves = save && save.top < window.innerHeight && save.bottom > window.innerHeight - 24;
  // And the notice that a reading failed.
  const late = document.querySelector('.late > p')?.getBoundingClientRect();
  const says = late && late.top < window.innerHeight && late.bottom > window.innerHeight - 24;
  return Math.min(
    along ? box.top : window.innerHeight,
    saves ? save.top : window.innerHeight,
    says ? late.top : window.innerHeight,
  );
}

/**
 * Runs once what changed is drawn and any row that opened for it has grown to its height: until then the page is too
 * short to scroll to a field in it. Only transitions are waited for, which end; an animation may run on and on.
 */
export function afterLayout(act: () => void): void {
  requestAnimationFrame(() => {
    requestAnimationFrame(() => {
      const growing =
        typeof document.getAnimations === 'function'
          ? document.getAnimations().filter((a) => a instanceof CSSTransition)
          : [];
      if (growing.length === 0) {
        act();
      } else {
        void Promise.allSettled(growing.map((a) => a.finished)).then(act);
      }
    });
  });
}

/** Scrolls just enough to show a message that lies below the window or under a bar along its bottom. */
export function uncover(target: HTMLElement | null | undefined): void {
  const gap = 8;
  // Twice: a bar reaches the bottom of the window only once the page has scrolled to it, and then covers the message.
  for (let look = 0; look < 2; look++) {
    const hidden = target ? target.getBoundingClientRect().bottom + gap - visibleBottom() : 0;
    if (hidden > 0) {
      window.scrollBy({ top: hidden, behavior: 'instant' });
      pageMoved();
    }
  }
}

/** Whether a table is in view already, its heading and its first line at least, so nothing needs to move to show it. */
export function startsInView(
  heading: HTMLElement | undefined,
  box: HTMLElement | undefined,
): boolean {
  const first = (box?.querySelector('tbody tr') ?? box)?.getBoundingClientRect();
  return (
    !heading ||
    !first ||
    (heading.getBoundingClientRect().top >= 0 && first.bottom <= visibleBottom())
  );
}

/**
 * Shows what just opened under a row where the table scrolls in a box: the row goes to the box's top, under its column
 * names. Where the window scrolls instead, nothing moves.
 */
export function showUnder(row: HTMLElement | null, opened: HTMLElement | null): void {
  const box = row?.closest<HTMLElement>('.scroll');
  if (!row || !opened || !box || box.scrollHeight <= box.clientHeight + 1) {
    return;
  }
  const edge = box.getBoundingClientRect();
  if (opened.getBoundingClientRect().bottom > edge.bottom) {
    const names = box.querySelector('thead')?.getBoundingClientRect().height ?? 0;
    box.scrollTop += row.getBoundingClientRect().top - edge.top - names;
    box.scrollIntoView({ block: 'nearest' });
    pageMoved();
  }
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
