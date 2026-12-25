import { pageMoved } from './bring-into-view';

/** A whole press of the pointer on an element, as a browser sends it. */
function press(on: HTMLElement, x: number, y: number): void {
  for (const type of ['pointerdown', 'mousedown', 'pointerup', 'mouseup', 'click']) {
    on.dispatchEvent(
      new MouseEvent(type, { bubbles: true, cancelable: true, clientX: x, clientY: y, detail: 1 }),
    );
  }
}

describe('a press after the page moved by itself', () => {
  function button(): { element: HTMLButtonElement; clicks: () => number } {
    let clicks = 0;
    const element = document.createElement('button');
    element.addEventListener('click', () => clicks++);
    document.body.append(element);
    return { element, clicks: () => clicks };
  }

  it('at the spot of the last one does nothing on what came under it [DSN-09]', () => {
    const [first, under] = [button(), button()];
    press(first.element, 100, 200);
    pageMoved();
    press(under.element, 104, 203);
    press(under.element, 104, 203);
    expect([first.clicks(), under.clicks()]).toEqual([1, 0]);
  });

  it('acts there once another control elsewhere was pressed [DSN-09]', () => {
    const [first, other, under] = [button(), button(), button()];
    press(first.element, 300, 500);
    pageMoved();
    press(other.element, 300, 700);
    press(under.element, 300, 500);
    expect([first.clicks(), other.clicks(), under.clicks()]).toEqual([1, 1, 1]);
  });
});
