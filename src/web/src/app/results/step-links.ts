import { Injectable, signal } from '@angular/core';

/** A step of another line's math that a number came from: that line opens its math at it (EXP-10). */
export interface StepLink {
  readonly line: string;
  /** The payment system, setting and status whose estimate it is of. */
  readonly of: string;
  readonly step: string;
}

@Injectable({ providedIn: 'root' })
export class StepLinks {
  readonly asked = signal<StepLink | null>(null);
}
