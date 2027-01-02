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

/** Who bills a supplier's claim, by the fee schedule that prices it (PS-04). */
const suppliers: Readonly<Record<string, string>> = {
  ambulance: 'ambulance supplier',
  'clinical-lab': 'laboratory',
  dmepos: 'DMEPOS supplier',
  'vaccine-administration': 'vaccine provider',
};

/** "hospital": who bills the claim an estimate is on, at a facility (PS-04); empty where there is one claim. */
export function billerOf(
  estimate: { readonly paymentSystem: string; readonly payee?: string | null },
  surgeryCenter = estimate.paymentSystem === 'asc',
): string {
  switch (estimate.payee) {
    case 'facility':
      return surgeryCenter ? 'surgery center' : 'hospital';
    case 'clinician':
      return 'clinician';
    case 'supplier':
      return suppliers[estimate.paymentSystem] ?? 'supplier';
    default:
      return '';
  }
}

/** Who an estimate on part of a line pays: the hospital or surgery center, the clinician or the supplier; else empty. */
export function payeeOf(estimate: {
  readonly paymentSystem: string;
  readonly payee?: string | null;
}): string {
  return estimate.payee === 'facility' ? billerOf(estimate) : (estimate.payee ?? '');
}

/** "the hospital’s claim", for an estimate on it; empty where there is one claim. */
export function claimOf(estimate: Parameters<typeof billerOf>[0]): string {
  const biller = billerOf(estimate);
  return biller === '' ? '' : `the ${biller}’s claim`;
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
