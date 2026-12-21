import { Component, inject, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { catchError, map, of } from 'rxjs';
import { Api } from '../api/api';

type Text =
  | { readonly kind: 'loading' }
  | { readonly kind: 'failed' }
  | { readonly kind: 'loaded'; readonly text: string };

/**
 * Legal notices and source (LIC-07): NOTICE with its warranty disclaimer, the license, the corresponding source
 * and this build, the CPT licensing notice (LIC-03), and that results are estimates.
 */
@Component({
  selector: 'app-about',
  styleUrl: './about.scss',
  template: `
    <h1>About Breaking B</h1>
    <p>
      Breaking B estimates Original Medicare Part B prices from CMS data and explains every step.
      Its results are estimates, not adjudicated payments.
    </p>

    <section aria-labelledby="notice-heading">
      <h2 id="notice-heading">Notice</h2>
      @switch (notice().kind) {
        @case ('loaded') {
          <pre>{{ text(notice()) }}</pre>
        }
        @case ('failed') {
          <p>
            The notice could not be read. Breaking B is provided as is, without warranty of any
            kind; see sections 15 and 16 of the license.
          </p>
        }
        @default {
          <p class="hint">Reading the notice…</p>
        }
      }
    </section>

    <section aria-labelledby="license-heading">
      <h2 id="license-heading">License</h2>
      <p>GNU Affero General Public License, version 3 only (AGPL-3.0-only).</p>
      @if (license().kind === 'loaded') {
        <pre class="license" tabindex="0" role="region" aria-label="License text">{{
          text(license())
        }}</pre>
      } @else {
        <button
          type="button"
          [attr.aria-disabled]="license().kind === 'loading'"
          (click)="showLicense()"
        >
          Show the license
        </button>
        @if (license().kind === 'failed') {
          <p role="alert">The license could not be read. Try again.</p>
        }
      }
    </section>

    <section aria-labelledby="source-heading">
      <h2 id="source-heading">Source and build</h2>
      @if (build(); as b) {
        <dl>
          <dt>Version</dt>
          <dd>{{ b.version }}{{ b.localBuild ? ' (local build)' : '' }}</dd>
          <dt>Commit</dt>
          <dd class="mono">
            {{ b.localBuild ? 'Local build' : b.commit }}
          </dd>
          <dt>Pricing engine</dt>
          <dd>{{ b.engineVersion }}</dd>
          <dt>Source</dt>
          <dd>
            @if (b.source) {
              <a [href]="b.source" rel="noopener noreferrer" target="_blank"
                >Corresponding source</a
              >
            } @else {
              Ask the operator of this instance for its source.
            }
          </dd>
        </dl>
      } @else {
        <p class="hint">Reading the build…</p>
      }
      <p><a href="/3rdpartylicenses.txt">Licenses of the web app's third-party components</a></p>
    </section>

    <section aria-labelledby="cpt-heading">
      <h2 id="cpt-heading">CPT licensing</h2>
      <p>
        Breaking B's source and release images ship without CPT content. CPT is copyrighted by the
        American Medical Association. The application can download CMS files containing CPT codes
        and descriptions, which are subject to AMA license terms. Users are responsible for ensuring
        they hold the appropriate licenses for their use of CPT content, including with AI features.
      </p>
    </section>
  `,
})
export class About {
  private readonly api = inject(Api);
  protected readonly build = toSignal(this.api.about().pipe(catchError(() => of(null))));
  protected readonly notice = toSignal(
    this.api.aboutNotice().pipe(
      map((text): Text => ({ kind: 'loaded', text })),
      catchError(() => of<Text>({ kind: 'failed' })),
    ),
    { initialValue: { kind: 'loading' } },
  );
  protected readonly license = signal<Text | { readonly kind: 'hidden' }>({ kind: 'hidden' });

  protected text(value: Text | { readonly kind: 'hidden' }): string {
    return value.kind === 'loaded' ? value.text : '';
  }

  protected showLicense(): void {
    if (this.license().kind === 'loading') {
      return;
    }
    this.license.set({ kind: 'loading' });
    this.api.aboutLicense().subscribe({
      next: (text) => {
        this.license.set({ kind: 'loaded', text });
      },
      error: () => {
        this.license.set({ kind: 'failed' });
      },
    });
  }
}
