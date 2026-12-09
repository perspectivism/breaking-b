import { Injectable, computed, inject, signal } from '@angular/core';
import { Api, type Schemas } from '../api/api';

type Rule = Schemas['RuleCoverageItem'];

/** The rule catalog with each rule's CMS sources (TST-10), read once, when first needed. */
@Injectable({ providedIn: 'root' })
export class Rules {
  private readonly api = inject(Api);
  private readonly rules = signal<readonly Rule[] | null>(null);
  private requested = false;
  private readonly byId = computed(() => new Map((this.rules() ?? []).map((r) => [r.id, r])));

  /** Starts reading the catalog, once. */
  load(): void {
    if (this.requested) {
      return;
    }
    this.requested = true;
    this.api.ruleCoverage().subscribe({
      next: (response) => {
        this.rules.set(response.rules);
      },
      error: () => {
        this.requested = false;
      },
    });
  }

  /** The rule, once the catalog is read. */
  find(id: string | null | undefined): Rule | null {
    return id ? (this.byId().get(id) ?? null) : null;
  }
}
