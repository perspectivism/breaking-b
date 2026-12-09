import { Injectable, signal } from '@angular/core';
import type { Schemas } from '../api/api';

export type DescriptionType = 'long' | 'short';

/** The preferred description type, saved in this browser (DESC-04). */
export const descriptionKey = 'breakingb.descriptions';

/** Which description of a code to show first (DESC-01, DESC-04). */
@Injectable({ providedIn: 'root' })
export class DescriptionPreference {
  readonly type = signal<DescriptionType>(saved());

  choose(type: DescriptionType): void {
    this.type.set(type);
    try {
      localStorage.setItem(descriptionKey, type);
    } catch {
      // Storage unavailable: the choice lasts for this page.
    }
  }

  /** The most complete description, or the preferred type where the code has one. */
  primary(item: Schemas['SearchItem']): string {
    const all = item.descriptions ?? [];
    const preferred = all.find((d) => d.type === this.type()) ?? (all.length > 0 ? all[0] : null);
    return preferred?.text ?? item.description ?? item.shortDescription ?? '';
  }

  /** Every other distinct description, each once (DESC-02). */
  others(item: Schemas['SearchItem']): Schemas['DescriptionItem'][] {
    const shown = this.primary(item);
    return (item.descriptions ?? []).filter((d) => d.text !== shown);
  }
}

function saved(): DescriptionType {
  try {
    return localStorage.getItem(descriptionKey) === 'short' ? 'short' : 'long';
  } catch {
    return 'long';
  }
}
