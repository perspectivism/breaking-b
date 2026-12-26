import { Injectable } from '@angular/core';
import { type Worksheet, emptyWorksheet, hasUploadMarks, newLine, wholeDate } from './model';

/** The tab's draft, in session storage (WS-07). */
export const draftKey = 'breakingb.draft';

/** The time of the last sign-out, in local storage so every tab sees it. It holds only a time. */
export const signedOutKey = 'breakingb.signedOut';

interface Draft {
  readonly account: string;
  readonly savedAt: number;
  readonly worksheet: Worksheet;
}

/**
 * The worksheet saved in this browser tab for refresh recovery (WS-07). Inputs only: estimates, history and
 * anything an upload marked stay in page memory (WS-05).
 */
@Injectable({ providedIn: 'root' })
export class Drafts {
  /** Whether session storage works here; without it, leaving the page warns. */
  readonly available = probe();

  /** Saves the worksheet for this account, or deletes the draft when an input is upload-marked. */
  save(account: string, worksheet: Worksheet): void {
    if (hasUploadMarks(worksheet) || worksheet.lines.length === 0) {
      this.clear();
      return;
    }
    const draft: Draft = { account, savedAt: Date.now(), worksheet };
    try {
      sessionStorage.setItem(draftKey, JSON.stringify(draft));
    } catch {
      // Full or unavailable: the worksheet stays in page memory, and leaving warns.
    }
  }

  /** The draft, only for the account that saved it and only if saved after the last sign-out; any other is deleted. */
  restore(account: string): Worksheet | null {
    const draft = read();
    if (!draft) {
      return null;
    }
    if (draft.account !== account || draft.savedAt <= signedOutAt()) {
      this.clear();
      return null;
    }
    // Drafts saved by an earlier version get the fields added since. A date still being typed is none: it would hold back every
    // rate from inside a closed section.
    const { publishedAsOf } = draft.worksheet;
    return {
      ...emptyWorksheet,
      ...draft.worksheet,
      publishedAsOf: wholeDate(publishedAsOf) ? publishedAsOf : '',
      lines: draft.worksheet.lines.map((l) => newLine(l)),
    };
  }

  clear(): void {
    try {
      sessionStorage.removeItem(draftKey);
    } catch {
      // Nothing to delete.
    }
  }
}

/** The last sign-out in any tab, or 0. */
export function signedOutAt(): number {
  try {
    return Number(localStorage.getItem(signedOutKey) ?? 0) || 0;
  } catch {
    return 0;
  }
}

function read(): Draft | null {
  try {
    const text = sessionStorage.getItem(draftKey);
    // Read as untrusted: another version of the app may have written it.
    const draft = text ? (JSON.parse(text) as Partial<Draft> | null) : null;
    return draft && typeof draft.account === 'string' && Array.isArray(draft.worksheet?.lines)
      ? (draft as Draft)
      : null;
  } catch {
    return null;
  }
}

function probe(): boolean {
  try {
    sessionStorage.setItem('breakingb.probe', '1');
    sessionStorage.removeItem('breakingb.probe');
    return true;
  } catch {
    return false;
  }
}
