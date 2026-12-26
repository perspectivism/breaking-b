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

/** "the hospital’s claim": the claim that who is paid for an estimate has it on (PS-04); empty where there is one claim. */
export function claimOf(estimate: {
  readonly paymentSystem: string;
  readonly payee?: string | null;
}): string {
  switch (estimate.payee) {
    case 'facility':
      return `the ${estimate.paymentSystem === 'asc' ? 'surgery center' : 'hospital'}’s claim`;
    case 'clinician':
      return 'the clinician’s claim';
    case 'supplier':
      return 'the other supplier’s claim';
    default:
      return '';
  }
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
