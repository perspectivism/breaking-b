import { Injectable } from '@angular/core';

type Ask = () => boolean | Promise<boolean>;

/** The open page's question before typed changes are dropped, for ways out that are no navigation, such as Sign out (DSN-09). */
@Injectable({ providedIn: 'root' })
export class Leaving {
  private page: Ask | null = null;

  /** A page that holds typed changes says how to ask; the function returned says it is gone. */
  opened(ask: Ask): () => void {
    this.page = ask;
    return () => {
      if (this.page === ask) {
        this.page = null;
      }
    };
  }

  /** Whether what is open may be left. */
  async may(): Promise<boolean> {
    return (await this.page?.()) ?? true;
  }
}
