import { HttpClient, HttpErrorResponse, type HttpResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { type MonoTypeOperatorFunction, Observable, retry, throwError, timer } from 'rxjs';
import type { components } from './contract';

/** What a load asks for: releases by ID, or all of a calendar year. */
export type LoadWhat = readonly string[] | { readonly year: number };

/** The REST API's types (API-01), generated from its OpenAPI document. */
export type Schemas = components['schemas'];

/** What to tell the user when AI could not answer: the server's reason when it gave one (ai.md). */
export function aiProblem(error: unknown): string {
  if (error instanceof HttpErrorResponse) {
    const body = error.error as { detail?: unknown } | null;
    if (typeof body?.detail === 'string') {
      return body.detail;
    }
    if (error.status === 0) {
      return 'Breaking B could not be reached. Check your connection, then try again.';
    }
  }
  return 'AI could not answer. Try again later.';
}

/** How soon, in milliseconds, and how often a request is sent again while Breaking B is not ready, as just after it starts. */
const starting = { every: 2000, times: 10 };
/** The same for what a line asks by itself, which nothing on the page asks again: also while Breaking B cannot be reached. */
const unreached = { every: 6000, times: 50 };

/**
 * Sends a lookup or an estimate again while Breaking B is still reading its data, so whoever opens the page as it starts
 * sees it wait and then answer, not fail (WS-07). None of these requests changes anything, so sending one twice is safe.
 */
function patient<T>(background = false): MonoTypeOperatorFunction<T> {
  return retry({
    count: background ? unreached.times : starting.times,
    delay: (error: unknown) => {
      const status = error instanceof HttpErrorResponse ? error.status : null;
      if (status === 503) {
        return timer(starting.every);
      }
      return background && status === 0 ? timer(unreached.every) : throwError(() => error);
    },
  });
}

/** The REST API, as this application calls it. */
@Injectable({ providedIn: 'root' })
export class Api {
  private readonly http = inject(HttpClient);

  about(): Observable<Schemas['AboutResponse']> {
    return this.http.get<Schemas['AboutResponse']>('/api/about');
  }

  /** Where an AI assistant connects, and how it signs in (MCP-06). */
  mcpConnection(): Observable<Schemas['McpConnectionResponse']> {
    return this.http.get<Schemas['McpConnectionResponse']>('/api/v1/mcp-connection');
  }

  /** The license text, AGPL-3.0-only (LIC-07). */
  aboutLicense(): Observable<string> {
    return this.http.get('/api/about/license', { responseType: 'text' });
  }

  /** The NOTICE file (LIC-07). */
  aboutNotice(): Observable<string> {
    return this.http.get('/api/about/notice', { responseType: 'text' });
  }

  account(): Observable<Schemas['AccountResponse']> {
    return this.http.get<Schemas['AccountResponse']>('/api/v1/account');
  }

  /** Ask about this price (AI-01): an answer with its citations; 503 with the reason when AI is unavailable. */
  ask(body: Schemas['QuestionBody']): Observable<Schemas['AnswerResponse']> {
    return this.http.post<Schemas['AnswerResponse']>('/api/v1/questions', body);
  }

  /** Every release the publishers list, with its status, and the dates ready to price (ING-23). */
  catalog(): Observable<Schemas['CatalogResponse']> {
    return this.http.get<Schemas['CatalogResponse']>('/api/v1/catalog');
  }

  /** A labeled AI explanation of a code's description (AI-14); 503 with the reason when AI is unavailable. */
  explain(body: Schemas['ExplainCodeBody']): Observable<Schemas['ExplainCodeResponse']> {
    return this.http.post<Schemas['ExplainCodeResponse']>('/api/v1/codes/explain', body);
  }

  glossary(): Observable<Schemas['GlossaryResponse']> {
    return this.http.get<Schemas['GlossaryResponse']>('/api/v1/glossary');
  }

  /**
   * Web lookup (AI-04, PS-11): without approved, the preview of what would be sent; with it, one approved batch and
   * its per-field outcomes and findings. 503 with the reason when AI or web lookup is off.
   */
  lookup(body: Schemas['LookupBody']): Observable<Schemas['LookupResponse']> {
    return this.http.post<Schemas['LookupResponse']>('/api/v1/lookups', body);
  }

  /** A paid lookup an agent asked for, as its person sees it: the preview, its status, and once confirmed its outcome (MCP-01). */
  lookupApproval(id: string): Observable<Schemas['LookupApprovalBody']> {
    return this.http.get<Schemas['LookupApprovalBody']>(
      `/api/v1/lookup-approvals/${encodeURIComponent(id)}`,
    );
  }

  /** Confirms an agent's lookup, once, before it expires; it then runs exactly as previewed (MCP-01). */
  confirmLookup(id: string): Observable<Schemas['LookupResponse']> {
    return this.http.post<Schemas['LookupResponse']>(
      `/api/v1/lookup-approvals/${encodeURIComponent(id)}`,
      {},
    );
  }

  /** Asks to load releases, or all of a year; the answer carries Retry-After (ING-23, ADR 0045). */
  load(what: LoadWhat): Observable<HttpResponse<Schemas['LoadStatusBody']>> {
    return this.http.post<Schemas['LoadStatusBody']>(
      '/api/v1/catalog/loads',
      Array.isArray(what) ? { releaseIds: what } : what,
      { observe: 'response' },
    );
  }

  loadStatus(id: string): Observable<Schemas['LoadStatusBody']> {
    return this.http.get<Schemas['LoadStatusBody']>(
      `/api/v1/catalog/loads/${encodeURIComponent(id)}`,
    );
  }

  /** Errors come back as problem details: 400 with field errors, 422 when nothing can be priced (API-03). */
  price(body: Schemas['PriceRequestBody']): Observable<Schemas['PriceResponse']> {
    return this.http.post<Schemas['PriceResponse']>('/api/v1/price', body).pipe(patient());
  }

  /** The same prices for rates shown while a person types (WS-08). */
  previewPrice(body: Schemas['PriceRequestBody']): Observable<Schemas['PriceResponse']> {
    return this.http
      .post<Schemas['PriceResponse']>('/api/v1/price?preview=true', body)
      .pipe(patient());
  }

  requiredInputs(body: Schemas['PriceRequestBody']): Observable<Schemas['RequiredInputsResponse']> {
    return this.http
      .post<Schemas['RequiredInputsResponse']>('/api/v1/required-inputs', body)
      .pipe(patient(true));
  }

  resolveLocation(zip: string, date: string): Observable<Schemas['LocationResponse']> {
    return this.http
      .post<Schemas['LocationResponse']>('/api/v1/locations/resolve', { zip, date })
      .pipe(patient());
  }

  ruleCoverage(): Observable<Schemas['RuleCoverageResponse']> {
    return this.http.get<Schemas['RuleCoverageResponse']>('/api/v1/rule-coverage');
  }

  /** Counties, and the CBSA each lies in, by name and state or FIPS code (WS-01). */
  searchCounties(q: string, date: string): Observable<Schemas['CountySearchResponse']> {
    return this.http
      .post<Schemas['CountySearchResponse']>('/api/v1/counties/search', { q, date })
      .pipe(patient());
  }

  /** Hospitals the OPPS pays, by name, CCN or NPI (PS-06). */
  searchHospitals(q: string, date: string): Observable<Schemas['HospitalSearchResponse']> {
    return this.http
      .post<Schemas['HospitalSearchResponse']>('/api/v1/hospitals/search', { q, date })
      .pipe(patient());
  }

  /** With byCode, the text is looked up as a code only, never by meaning (WS-05). */
  searchCodes(q: string, date: string, byCode = false): Observable<Schemas['SearchResponse']> {
    return this.http
      .post<Schemas['SearchResponse']>(
        '/api/v1/codes/search',
        byCode ? { q, date, byCode } : { q, date },
      )
      .pipe(patient(byCode));
  }

  /** Modifiers in effect on a date, by code or description (MOD-02). */
  searchModifiers(q: string, date: string): Observable<Schemas['SearchResponse']> {
    return this.http
      .post<Schemas['SearchResponse']>('/api/v1/modifiers/search', { q, date })
      .pipe(patient());
  }

  /** Where a file came from: its links, checksums, field positions and archived copy (EXP-03). */
  source(id: string): Observable<Schemas['SourceResponse']> {
    return this.http.get<Schemas['SourceResponse']>(`/api/v1/sources/${encodeURIComponent(id)}`);
  }

  /** The archived copy of a file, where its terms permit (EXP-03); access is checked on each download. */
  sourceFile(id: string): Observable<HttpResponse<Blob>> {
    return this.http.get(`/api/v1/sources/${encodeURIComponent(id)}/file`, {
      observe: 'response',
      responseType: 'blob',
    });
  }
}
