import { HttpErrorResponse } from '@angular/common/http';
import { DOCUMENT, Injectable, type Signal, computed, inject, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { catchError, firstValueFrom, of } from 'rxjs';
import { Api, type Schemas } from '../api/api';

/** A file's citation as it loads (EXP-03). */
export type CitationState =
  | { readonly kind: 'loading' }
  | { readonly kind: 'failed' }
  | { readonly kind: 'loaded'; readonly source: Schemas['SourceResponse'] };

/** The rules' names, read once, for the math and the check list (TST-10). */
@Injectable({ providedIn: 'root' })
export class RuleNames {
  private readonly coverage = toSignal(
    inject(Api)
      .ruleCoverage()
      .pipe(catchError(() => of(null))),
  );
  private readonly names = computed(
    () => new Map((this.coverage()?.rules ?? []).map((r) => [r.id, r.name])),
  );

  /** The rule's name, or its ID until the names are read. */
  name(id: string): string {
    return this.names().get(id) ?? id;
  }
}

/** Citations of the files a result cites, read once each while the page is open, and their archived copies. */
@Injectable({ providedIn: 'root' })
export class Sources {
  private readonly api = inject(Api);
  private readonly document = inject(DOCUMENT);
  private readonly cache = new Map<string, Signal<CitationState>>();

  citation(id: string): Signal<CitationState> {
    let found = this.cache.get(id);
    if (!found) {
      const state = signal<CitationState>({ kind: 'loading' });
      this.api.source(id).subscribe({
        next: (source) => {
          state.set({ kind: 'loaded', source });
        },
        error: () => {
          state.set({ kind: 'failed' });
        },
      });
      found = state.asReadonly();
      this.cache.set(id, found);
    }
    return found;
  }

  /** Every citation, once read; a citation that cannot be read is left out. */
  async all(ids: Iterable<string>): Promise<Map<string, Schemas['SourceResponse']>> {
    const found = new Map<string, Schemas['SourceResponse']>();
    await Promise.all(
      [...new Set(ids)].map(async (id) => {
        try {
          found.set(id, await firstValueFrom(this.api.source(id)));
        } catch {
          // The copy says the citation could not be read.
        }
      }),
    );
    return found;
  }

  /**
   * Downloads the archived copy through the application behind sign-in (EXP-03, API-04); access is checked now,
   * so a withdrawn file is refused. Returns why it was refused, or null.
   */
  async download(id: string, name: string): Promise<string | null> {
    try {
      const response = await firstValueFrom(this.api.sourceFile(id));
      const url = URL.createObjectURL(response.body ?? new Blob());
      const link = this.document.createElement('a');
      link.href = url;
      link.download = name;
      link.click();
      setTimeout(() => {
        URL.revokeObjectURL(url);
      });
      return null;
    } catch (error) {
      if (error instanceof HttpErrorResponse && error.error instanceof Blob) {
        try {
          const problem = JSON.parse(await error.error.text()) as { detail?: unknown };
          if (typeof problem.detail === 'string') {
            return problem.detail;
          }
        } catch {
          // Not a problem-details body.
        }
      }
      return 'The archived copy could not be downloaded. Try again.';
    }
  }
}
