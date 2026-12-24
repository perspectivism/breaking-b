import { describe, expect, it } from 'vitest';
import type { Schemas } from '../api/api';
import { entries, given, hasList, stateOf } from './payment-modifiers';

const role = (more: Partial<Schemas['PaymentModifierState']>): Schemas['PaymentModifierState'] =>
  ({
    status: 'confirmed',
    found: ['QA'],
    confirmed: ['QA'],
    ...more,
  }) as Schemas['PaymentModifierState'];

describe('payment modifiers', () => {
  it('asks for a look at a list saved blank although Medicare names something', () => {
    expect(stateOf(role({}))).toBe('confirmed');
    expect(stateOf(role({ confirmed: [] }))).toBe('blank');
    expect(stateOf(role({ confirmed: [], found: [] }))).toBe('confirmed');
    expect(stateOf(role({ status: 'changedByCms', confirmed: [] }))).toBe('changedByCms');
  });

  it('sets apart the rules nothing is named for, and starts a box with the list saved', () => {
    expect(hasList(role({}))).toBe(true);
    expect(hasList(role({ status: 'notRead', found: [], confirmed: null }))).toBe(false);
    expect(hasList(role({ status: 'notRead', readOn: '2026-12-01' }))).toBe(false);
    expect(given(role({ found: ['QA', 'QB'] }))).toBe('QA');
    expect(given(role({ status: 'toConfirm', found: ['QA', 'QB'] }))).toBe('QA, QB');
    expect(given(role({ found: ['QA'], confirmed: [] }))).toBe('');
  });

  it('reads a box as entries', () => {
    expect(entries(' qa, ,qb ')).toEqual(['QA', 'QB']);
    expect(entries(undefined)).toEqual([]);
  });
});
