import { Injectable, signal } from '@angular/core';

/** Which of a line's estimates one is, for a number that leads to another estimate's step. */
export function estimateOf(estimate: {
  readonly paymentSystem: string;
  readonly payee?: string | null;
  readonly setting?: string | null;
  readonly qpStatus?: string | null;
}): string {
  return [estimate.paymentSystem, estimate.payee, estimate.setting, estimate.qpStatus]
    .map((v) => v ?? '')
    .join('|');
}

/** A step of another estimate's math that a number came from: that one opens its math at it (EXP-10). */
export interface StepLink {
  readonly line: string;
  /** Which of the line's estimates (estimateOf). */
  readonly of: string;
  readonly step: string;
}

@Injectable({ providedIn: 'root' })
export class StepLinks {
  readonly asked = signal<StepLink | null>(null);
}
