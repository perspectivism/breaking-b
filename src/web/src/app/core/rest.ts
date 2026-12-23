/**
 * Lets the browser paint, and answer the person, before the next piece of work. Starting up is then several short steps
 * instead of one long one that nothing gets through (DSN-04, Total Blocking Time).
 */
export function rest(): Promise<void> {
  return new Promise((done) => setTimeout(done));
}
