import { Injectable, computed, inject } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { catchError, of } from 'rxjs';
import { Api, Schemas } from '../api/api';

export type GlossaryTerm = Schemas['GlossaryTerm'];

/** The glossary, read once for every popover and the glossary page. */
@Injectable({ providedIn: 'root' })
export class GlossaryService {
  private readonly loaded = toSignal(
    inject(Api)
      .glossary()
      .pipe(catchError(() => of(null))),
  );

  /** Every term, or null until loaded or when the glossary could not be read. */
  readonly terms = computed(() => this.loaded()?.items ?? null);

  find(term: string): GlossaryTerm | undefined {
    return this.terms()?.find((t) => t.term === term);
  }
}

/** The glossary page's anchor for a term. */
export function anchor(term: string): string {
  return term.toLowerCase().replace(/[^a-z0-9]+/g, '-');
}
