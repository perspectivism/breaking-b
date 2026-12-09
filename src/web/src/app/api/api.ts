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

  glossary(): Observable<Schemas['GlossaryResponse']> {
    return this.http.get<Schemas['GlossaryResponse']>('/api/v1/glossary');
  }
}
