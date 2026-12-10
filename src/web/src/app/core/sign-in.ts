import type { HttpInterceptorFn } from '@angular/common/http';
import { DOCUMENT, Injectable, inject } from '@angular/core';
import type { AccountInfo, IPublicClientApplication } from '@azure/msal-browser';
import { from, switchMap } from 'rxjs';

/** How this instance signs people in, as the server writes it into the page (IAM-01). */
export interface SignInSettings {
  readonly mode: 'development' | 'entra';
  readonly authority?: string;
  readonly clientId?: string;
  readonly scope?: string;
}

/** The settings in the page's meta element; development sign-in when there are none. */
export function readSignIn(document: Document): SignInSettings {
  const content = document.querySelector('meta[name="breakingb-sign-in"]')?.getAttribute('content');
  try {
    const parsed = content ? (JSON.parse(content) as Partial<SignInSettings>) : null;
    if (parsed?.mode === 'entra' && parsed.authority && parsed.clientId && parsed.scope) {
      return {
        mode: 'entra',
        authority: parsed.authority,
        clientId: parsed.clientId,
        scope: parsed.scope,
      };
    }
  } catch {
    // Unreadable: development sign-in, which a deployment refuses, so nothing is signed in.
  }
  return { mode: 'development' };
}

/**
 * Entra sign-in for the web app (IAM-01, ADR 0011) through the Microsoft Authentication Library (MSAL), loaded only
 * when the instance uses Entra. Sign-in and sign-out redirect; tokens are kept for the tab's session and renewed
 * silently, and a token that needs the person again sends them to sign in.
 */
@Injectable({ providedIn: 'root' })
export class SignIn {
  readonly settings = readSignIn(inject(DOCUMENT));
  private client: Promise<IPublicClientApplication> | null = null;

  get entra(): boolean {
    return this.settings.mode === 'entra';
  }

  /** The signed-in account after any redirect back from sign-in, or null. */
  async account(): Promise<AccountInfo | null> {
    const client = await this.msal();
    const result = await client.handleRedirectPromise();
    const account =
      result?.account ?? client.getActiveAccount() ?? client.getAllAccounts().at(0) ?? null;
    client.setActiveAccount(account);
    return account;
  }

  async signIn(): Promise<void> {
    await (await this.msal()).loginRedirect({ scopes: [this.scope] });
  }

  async signOut(): Promise<void> {
    const client = await this.msal();
    await client.logoutRedirect({ account: client.getActiveAccount() });
  }

  /** An access token for the API, or never, while the browser goes to sign in. */
  async token(): Promise<string> {
    const client = await this.msal();
    const { InteractionRequiredAuthError } = await import('@azure/msal-browser');
    const account = client.getActiveAccount();
    if (account) {
      try {
        return (await client.acquireTokenSilent({ scopes: [this.scope], account })).accessToken;
      } catch (error) {
        if (!(error instanceof InteractionRequiredAuthError)) {
          throw error;
        }
      }
    }
    await client.acquireTokenRedirect({ scopes: [this.scope] });
    return new Promise<string>(() => undefined);
  }

  private get scope(): string {
    return this.settings.scope ?? '';
  }

  private msal(): Promise<IPublicClientApplication> {
    this.client ??= import('@azure/msal-browser').then(
      ({ createStandardPublicClientApplication }) =>
        createStandardPublicClientApplication({
          auth: {
            clientId: this.settings.clientId ?? '',
            authority: this.settings.authority,
            redirectUri: `${location.origin}/`,
            postLogoutRedirectUri: `${location.origin}/`,
          },
          cache: { cacheLocation: 'sessionStorage' },
        }),
    );
    return this.client;
  }
}

/** Sends the Entra access token with every API call. */
export const bearer: HttpInterceptorFn = (request, next) => {
  const signIn = inject(SignIn);
  if (!signIn.entra || !request.url.startsWith('/api/')) {
    return next(request);
  }
  return from(signIn.token()).pipe(
    switchMap((token) => next(request.clone({ setHeaders: { Authorization: `Bearer ${token}` } }))),
  );
};
