import {
  modifierWords,
  modifiersToAdd,
  otherModifiers,
  recommendedModifiers,
} from './modifier-choices';

describe('modifier choices', () => {
  // As CMS's October 2026 equipment file has them for A4636, E0747 and A4217.
  const grip = ['NU', 'RR', 'UE', 'KE NU', 'KE RR', 'KE UE'];
  const stimulator = ['KF NU', 'KF RR', 'KF UE'];
  const water = ['AU'];

  it('asks for the fewest modifiers that give a rate, each on its own', () => {
    expect(modifiersToAdd(grip, [])).toEqual([['NU'], ['RR'], ['UE']]);
    expect(modifiersToAdd(grip, ['KE'])).toEqual([['NU'], ['RR'], ['UE']]);
    expect(modifiersToAdd(stimulator, [])).toEqual([
      ['KF', 'NU'],
      ['KF', 'RR'],
      ['KF', 'UE'],
    ]);
    expect(modifiersToAdd(stimulator, ['NU'])).toEqual([['KF']]);
    // One the rate does not depend on is no reason to ask for less.
    expect(modifiersToAdd(grip, ['KX'])).toEqual([['NU'], ['RR'], ['UE']]);
  });

  it('asks for nothing once a rate is found, or where none has these together', () => {
    expect(modifiersToAdd(grip, ['NU'])).toEqual([]);
    expect(modifiersToAdd(grip, ['NU', 'KE'])).toEqual([]);
    expect(modifiersToAdd(grip, ['NU', 'RR'])).toEqual([]);
    expect(modifiersToAdd([], [])).toEqual([]);
  });

  it('says a modifier every way needs once', () => {
    expect(modifierWords(modifiersToAdd(grip, []))).toBe('NU, RR or UE');
    expect(modifierWords(modifiersToAdd(stimulator, []))).toBe('KF with NU, RR or UE');
    expect(modifierWords(modifiersToAdd(stimulator, ['RR']))).toBe('KF');
    expect(modifierWords([['KF', 'RR']])).toBe('KF and RR');
  });

  it('lists each modifier once, those the code needs first', () => {
    expect(recommendedModifiers(grip)).toEqual(['NU', 'RR', 'UE']);
    expect(otherModifiers(grip)).toEqual(['KE']);
    expect(recommendedModifiers(stimulator)).toEqual(['KF', 'NU', 'RR', 'UE']);
    expect(otherModifiers(stimulator)).toEqual([]);
    expect(recommendedModifiers(water)).toEqual(['AU']);
    expect(otherModifiers(water)).toEqual([]);
  });
});
