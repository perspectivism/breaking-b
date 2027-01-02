import { HttpClient, type HttpResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import type { Observable } from 'rxjs';
import type { Schemas } from '../api/api';
import { Patience } from '../api/patience';

/** How many reconciliation lines a page shows: a screen or two, the most money to check on the first (RCN-05). */
export const reconciliationPage = 10;

/** Lines of a job on a page: a page of the table fits in a screen or two. */
export const resultsPage = 10;

const jobs = '/api/v1/jobs';

/** Which results a page shows (BULK-11). */
export interface ResultFilter {
  /** What came of a line, as the summary counts it: a line Medicare's edits deny is not among the priced. */
  readonly outcome?: string;
  readonly flagged?: boolean;
  readonly reason?: string;
}

/** The download files of a complete job (BULK-11), and its skipped claims (BULK-02). */
export type Download =
  'results.csv' | 'summary.csv' | 'results.json' | 'results.ndjson' | 'skipped.csv';

/** The download files of a complete payment reconciliation (RCN-05). */
export type ReconciliationDownload =
  | 'reconciliation.csv'
  | 'reconciliation-summary.csv'
  | 'reconciliation.json'
  | 'reconciliation.ndjson';

/** Bulk jobs over REST (BULK-01): each person reaches only their own. */
@Injectable({ providedIn: 'root' })
export class JobsApi {
  private readonly http = inject(HttpClient);
  private readonly patience = inject(Patience);

  list(): Observable<Schemas['JobListBody']> {
    return this.http.get<Schemas['JobListBody']>(jobs);
  }

  get(id: string): Observable<Schemas['JobBody']> {
    return this.http.get<Schemas['JobBody']>(`${jobs}/${encodeURIComponent(id)}`);
  }

  /**
   * Streams the file as the body; it is never stored (BULK-05). The key makes a retry of the same file return the same
   * job (API-03).
   */
  /** Adds files as one job, one after another in the body; their sizes let the server say which file it means (RCN-01). */
  upload(
    files: readonly Blob[],
    provisional: boolean,
    key: string,
    qpStatus = '',
  ): Observable<Schemas['JobBody']> {
    const query = [
      ...(provisional ? ['provisional=true'] : []),
      ...(qpStatus === '' ? [] : [`qpStatus=${qpStatus}`]),
      ...files.map((f) => `fileSize=${String(f.size)}`),
    ];
    // The key makes sending the same files again safe.
    return this.http
      .post<Schemas['JobBody']>(
        `${jobs}?${query.join('&')}`,
        files.length === 1 ? files[0] : new Blob([...files]),
        {
          headers: {
            // The server reads the format from the bytes; browsers name the same file differently.
            'Content-Type': 'application/octet-stream',
            'Idempotency-Key': key,
          },
        },
      )
      .pipe(this.patience.untilStarted());
  }

  review(id: string, body: Schemas['JobReviewBody']): Observable<Schemas['JobBody']> {
    return this.http.patch<Schemas['JobBody']>(`${jobs}/${encodeURIComponent(id)}`, body);
  }

  /** Deletes a job. When the page itself is closing, the request is told to outlive it. */
  delete(id: string, closing = false): Observable<unknown> {
    return this.http.delete(`${jobs}/${encodeURIComponent(id)}`, { keepalive: closing });
  }

  claims(
    id: string,
    after: number,
    flagged: boolean,
    count = 100,
  ): Observable<Schemas['JobClaimsBody']> {
    const query = new URLSearchParams({ after: String(after), count: String(count) });
    if (flagged) {
      query.set('flagged', 'true');
    }
    return this.http.get<Schemas['JobClaimsBody']>(
      `${jobs}/${encodeURIComponent(id)}/claims?${query}`,
    );
  }

  skipped(id: string, after: number, count = 100): Observable<Schemas['JobSkippedBody']> {
    const query = new URLSearchParams({
      after: String(after),
      count: String(count),
      otherInsurer: 'false',
    });
    return this.http.get<Schemas['JobSkippedBody']>(
      `${jobs}/${encodeURIComponent(id)}/skipped?${query}`,
    );
  }

  summary(id: string): Observable<Schemas['JobSummary']> {
    return this.http.get<Schemas['JobSummary']>(`${jobs}/${encodeURIComponent(id)}/summary`);
  }

  results(
    id: string,
    after: string | null,
    filter: ResultFilter,
    count = resultsPage,
  ): Observable<Schemas['JobResultsBody']> {
    const query = new URLSearchParams({ count: String(count) });
    if (after) {
      query.set('after', after);
    }
    if (filter.outcome) {
      query.set('outcome', filter.outcome);
    }
    if (filter.flagged !== undefined) {
      query.set('flagged', String(filter.flagged));
    }
    if (filter.reason) {
      query.set('reason', filter.reason);
    }
    return this.http.get<Schemas['JobResultsBody']>(
      `${jobs}/${encodeURIComponent(id)}/results?${query}`,
    );
  }

  /** Attaches an 835 to the job (RCN-01): streamed as the body, and never stored as a file (RCN-04). */
  attach(id: string, file: Blob): Observable<Schemas['ReconciliationSummary']> {
    return this.http.post<Schemas['ReconciliationSummary']>(
      `${jobs}/${encodeURIComponent(id)}/remittances`,
      file,
      { headers: { 'Content-Type': 'application/octet-stream' } },
    );
  }

  reconciliation(id: string): Observable<Schemas['ReconciliationSummary']> {
    return this.http.get<Schemas['ReconciliationSummary']>(
      `${jobs}/${encodeURIComponent(id)}/reconciliation`,
    );
  }

  /** Compares again with the releases published by a day, or with the job's own data (ING-19). */
  compareAsOf(
    id: string,
    publishedAsOf: string | null,
  ): Observable<Schemas['ReconciliationSummary']> {
    return this.http.put<Schemas['ReconciliationSummary']>(
      `${jobs}/${encodeURIComponent(id)}/reconciliation`,
      { publishedAsOf },
    );
  }

  deleteReconciliation(id: string): Observable<unknown> {
    return this.http.delete(`${jobs}/${encodeURIComponent(id)}/reconciliation`);
  }

  /** A page of the report's lines, each estimate with its steps, which Show the math opens. */
  reconciliationLines(
    id: string,
    after: number,
    only: { readonly status?: string | null; readonly code?: string | null },
    count = reconciliationPage,
  ): Observable<Schemas['ReconciliationLinesBody']> {
    const query = new URLSearchParams({
      after: String(after),
      count: String(count),
      trace: 'true',
    });
    if (only.status) {
      query.set('status', only.status);
    }
    if (only.code) {
      query.set('code', only.code);
    }
    return this.http.get<Schemas['ReconciliationLinesBody']>(
      `${jobs}/${encodeURIComponent(id)}/reconciliation/lines?${query}`,
    );
  }

  /** A download, read behind sign-in; it changes nothing on the server (BULK-05). */
  download(
    id: string,
    file: Download | ReconciliationDownload,
    traces = false,
  ): Observable<HttpResponse<Blob>> {
    return this.http.get(
      `${jobs}/${encodeURIComponent(id)}/${file}${traces ? '?trace=true' : ''}`,
      {
        observe: 'response',
        responseType: 'blob',
      },
    );
  }
}
