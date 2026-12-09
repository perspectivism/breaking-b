import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import type { components } from './contract';

/** The REST API's types (API-01), generated from its OpenAPI document. */
export type Schemas = components['schemas'];

/** The REST API, as this application calls it. */
@Injectable({ providedIn: 'root' })
export class Api {
  private readonly http = inject(HttpClient);

  about(): Observable<Schemas['AboutResponse']> {
    return this.http.get<Schemas['AboutResponse']>('/api/about');
  }

  account(): Observable<Schemas['AccountResponse']> {
    return this.http.get<Schemas['AccountResponse']>('/api/v1/account');
  }

  glossary(): Observable<Schemas['GlossaryResponse']> {
    return this.http.get<Schemas['GlossaryResponse']>('/api/v1/glossary');
  }

  /** Errors come back as problem details: 400 with field errors, 422 when nothing can be priced (API-03). */
  price(body: Schemas['PriceRequestBody']): Observable<Schemas['PriceResponse']> {
    return this.http.post<Schemas['PriceResponse']>('/api/v1/price', body);
  }

  requiredInputs(body: Schemas['PriceRequestBody']): Observable<Schemas['RequiredInputsResponse']> {
    return this.http.post<Schemas['RequiredInputsResponse']>('/api/v1/required-inputs', body);
  }

  resolveLocation(zip: string, date: string): Observable<Schemas['LocationResponse']> {
    return this.http.post<Schemas['LocationResponse']>('/api/v1/locations/resolve', { zip, date });
  }

  searchCodes(q: string, date: string): Observable<Schemas['SearchResponse']> {
    return this.http.post<Schemas['SearchResponse']>('/api/v1/codes/search', { q, date });
  }
}
