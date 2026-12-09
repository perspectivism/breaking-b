import { DOCUMENT, Injectable, inject, signal } from '@angular/core';
import { Api } from '../api/api';
import { Drafts, signedOutAt, signedOutKey } from '../worksheet/drafts';

/** When this tab signed in, in session storage: a tab that signed in before the last sign-out is signed out. */
export const signedInKey = 'breakingb.signedIn';

export type AccountState =
  | { readonly kind: 'checking' }
  | { readonly kind: 'signedIn'; readonly id: string; readonly roles: readonly string[] }
  | { readonly kind: 'signedOut' }
  | { readonly kind: 'failed' };

/**
 * Who is signed in, and sign-out across tabs (WS-07, ADR 0023). Nothing is shown until this is known. Until
 * Entra sign-in (B8), development sign-in has no real sign-out: Sign out clears this browser's state and Sign
 * in asks the server again.
 */
@Injectable({ providedIn: 'root' })
export class AccountService {
  private readonly api = inject(Api);
  private readonly drafts = inject(Drafts);
  readonly state = signal<AccountState>({ kind: 'checking' });

  constructor() {
    const view = inject(DOCUMENT).defaultView;
    // Another tab signed out: clear this one too.
    view?.addEventListener('storage', (event) => {
      if (event.key === signedOutKey && event.newValue) {
        this.signedOut();
      }
    });
    // Shown again from the back/forward cache: check before showing anything.
    view?.addEventListener('pageshow', (event) => {
      if (event.persisted) {
        this.check();
      }
    });
    this.check();
  }

  check(): void {
    if (signedOutAt() > 0 && signedInAt() < signedOutAt()) {
      this.signedOut();
      return;
    }
    this.state.set({ kind: 'checking' });
    this.api.account().subscribe({
      next: (account) => {
        this.state.set({ kind: 'signedIn', id: account.id, roles: account.roles });
      },
      error: () => {
        this.state.set({ kind: 'failed' });
      },
    });
  }

  signIn(): void {
    write(() => {
      sessionStorage.setItem(signedInKey, String(Date.now()));
    });
    this.check();
  }

  signOut(): void {
    write(() => {
      localStorage.setItem(signedOutKey, String(Date.now()));
    });
    this.signedOut();
  }

  private signedOut(): void {
    this.drafts.clear();
    write(() => {
      sessionStorage.removeItem(signedInKey);
    });
    this.state.set({ kind: 'signedOut' });
  }
}

function signedInAt(): number {
  try {
    return Number(sessionStorage.getItem(signedInKey) ?? 0) || 0;
  } catch {
    return 0;
  }
}

function write(action: () => void): void {
  try {
    action();
  } catch {
    // Storage unavailable: the state lasts for this page.
  }
}
