import { Directive, ElementRef, inject, input } from '@angular/core';

/**
 * What a field takes, key by key: the characters that can be in it at all, and what it can hold while it is typed. A comma
 * or point is taken even where the number can have none: left out, 2,5 would read 25. The field's check says what is wrong.
 */
const kinds = {
  money: { mode: 'decimal', characters: /^[\d.,$]$/, whole: /^\$?[\d,]*\.?\d*$/ },
  // A phone's decimal keypad can lack a minus.
  percent: { mode: 'text', characters: /^[\d.,-]$/, whole: /^-?[\d,]*\.?\d*$/ },
  units: { mode: 'decimal', characters: /^[\d.,]$/, whole: /^[\d,]*\.?\d*$/ },
  whole: { mode: 'numeric', characters: /^[\d.,]$/, whole: /^[\d,]*\.?\d*$/ },
  zip: { mode: 'numeric', characters: /^[\d-]$/, whole: /^\d*-?\d*$/ },
} as const;

export type Kind = keyof typeof kinds;

/**
 * Whether a key does anything in a field of this kind: a letter in an amount or a second decimal point does not. Text that
 * is wrong already, from a paste, can still be corrected key by key.
 */
export function takes(
  kind: Kind,
  before: string,
  typed: string,
  from: number,
  to: number,
): boolean {
  const { characters, whole } = kinds[kind];
  if (!Array.from(typed).every((c) => characters.test(c))) {
    return false;
  }
  return whole.test(before.slice(0, from) + typed + before.slice(to)) || !whole.test(before);
}

/** A number without its thousands separators, where each stands in its place: 1,234 but not 12,50 or 0,500. */
export function ungrouped(text: string): string {
  return /^[1-9]\d{0,2}(,\d{3})+(\.\d*)?$/.test(text) ? text.replaceAll(',', '') : text;
}

/**
 * Pasted text without what cannot change the number: spaces around it, a currency sign, thousands separators in their
 * places, a percent sign. Anything else stays for the field's check, since dropping it could make another amount: 12O.50
 * is not 12.50.
 */
export function cleaned(kind: Kind, pasted: string): string {
  // Zero-width spaces come along from web pages and spreadsheets.
  let text = pasted.replace(/[\u200b\ufeff]/g, '').trim();
  if (kind === 'money') {
    text = text.replace(/^(USD|US)?\s*\$?\s*(?=[\d.])/i, '').replace(/(?<=\d)\s*USD$/i, '');
  }
  if (kind === 'percent') {
    text = text.replace(/^[\u2212\u2013]/, '-').replace(/\s*%$/, '');
  }
  if (kind === 'zip') {
    text = text.replace(/^(\d{5})\s*[-\u2013\s]\s*(\d{4})$/, '$1-$2');
  }
  return kind === 'money' || kind === 'units' ? ungrouped(text) : text;
}

/**
 * A number's text box (DSN-09): the keyboard a phone shows for it, no key that can never be right, and pasted text without
 * its currency sign and the like. A paste that is wrong otherwise stays as it is, and is checked when the field is left.
 */
@Directive({
  selector: 'input[appTyped]',
  host: {
    '[attr.inputmode]': 'mode()',
    '(beforeinput)': 'hold($event)',
    '(paste)': 'paste($event)',
  },
})
export class Typed {
  readonly kind = input.required<Kind>({ alias: 'appTyped' });

  private readonly field = inject<ElementRef<HTMLInputElement>>(ElementRef).nativeElement;

  protected mode(): string {
    return kinds[this.kind()].mode;
  }

  protected paste(event: ClipboardEvent): void {
    const pasted = event.clipboardData?.getData('text') ?? '';
    const text = cleaned(this.kind(), pasted);
    // What needs no cleaning is the browser's to insert, with its own undo.
    const { maxLength } = this.field;
    if (this.field.readOnly || (text === pasted && (maxLength < 0 || text.length <= maxLength))) {
      return;
    }
    event.preventDefault();
    // Kept whole when it is too long, so that the field's check says so: cut short, it could be another ZIP code.
    const most = this.field.getAttribute('maxlength');
    this.field.removeAttribute('maxlength');
    // The only way that keeps the browser's own undo: with setRangeText, Ctrl+Z would undo what was typed in another field.
    // eslint-disable-next-line @typescript-eslint/no-deprecated
    if (!this.field.ownerDocument.execCommand('insertText', false, text)) {
      const { value, selectionStart, selectionEnd } = this.field;
      this.field.setRangeText(
        text,
        selectionStart ?? value.length,
        selectionEnd ?? value.length,
        'end',
      );
      this.field.dispatchEvent(
        new InputEvent('input', { bubbles: true, inputType: 'insertFromPaste' }),
      );
    }
    if (most !== null) {
      this.field.setAttribute('maxlength', most);
    }
  }

  protected hold(event: InputEvent): void {
    const { value, selectionStart, selectionEnd } = this.field;
    if (
      event.inputType === 'insertText' &&
      event.data !== null &&
      !takes(
        this.kind(),
        value,
        event.data,
        selectionStart ?? value.length,
        selectionEnd ?? value.length,
      )
    ) {
      event.preventDefault();
    }
  }
}
