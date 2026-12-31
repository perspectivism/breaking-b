import { HttpClient, HttpErrorResponse, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import type { Observable } from 'rxjs';
import type { Schemas } from '../api/api';

const admin = '/api/v1/admin';

/** The detail of a refused change (problem details, API-03), or a plain message when there is none. */
export function refusal(error: unknown): string {
  if (error instanceof HttpErrorResponse) {
    const body = error.error as { detail?: unknown; errors?: { message?: unknown }[] } | null;
    if (typeof body?.detail === 'string') {
      return body.detail;
    }
    if (error.status === 0) {
      return 'Breaking B could not be reached. Check your connection, then try again.';
    }
    if (error.status === 403) {
      return 'Only an Admin, in this web app, can do this.';
    }
  }
  return 'The change was not made. Try again.';
}

/** Administration (ADM-01 to ADM-10): every call needs the web app's own token and the Admin role. */
@Injectable({ providedIn: 'root' })
export class AdminApi {
  private readonly http = inject(HttpClient);

  setup(): Observable<Schemas['SetupResponse']> {
    return this.http.get<Schemas['SetupResponse']>(`${admin}/setup`);
  }

  setupProgress(): Observable<Schemas['SetupProgress']> {
    return this.http.get<Schemas['SetupProgress']>(`${admin}/setup/progress`);
  }

  checkFiles(): Observable<Schemas['FileCheck']> {
    return this.http.post<Schemas['FileCheck']>(`${admin}/checks`, null);
  }

  finishSetup(body: Schemas['SetupBody']): Observable<Schemas['SetupResponse']> {
    return this.http.post<Schemas['SetupResponse']>(`${admin}/setup`, body);
  }

  status(): Observable<Schemas['AdminStatus']> {
    return this.http.get<Schemas['AdminStatus']>(`${admin}/status`);
  }

  meaning(): Observable<Schemas['MeaningState']> {
    return this.http.get<Schemas['MeaningState']>(`${admin}/ai/search-by-meaning`);
  }

  settings(): Observable<Schemas['SettingsResponse']> {
    return this.http.get<Schemas['SettingsResponse']>(`${admin}/settings`);
  }

  saveSettings(section: string, value: unknown): Observable<Schemas['SettingsResponse']> {
    return this.http.put<Schemas['SettingsResponse']>(
      `${admin}/settings/${encodeURIComponent(section)}`,
      value,
    );
  }

  exportSettings(): Observable<Blob> {
    return this.http.get(`${admin}/settings/export`, { responseType: 'blob' });
  }

  /** The API's OpenAPI description, which only a signed-in caller can read with Entra. */
  apiDescription(): Observable<Blob> {
    return this.http.get('/openapi/v1.json', { responseType: 'blob' });
  }

  importSettings(file: unknown): Observable<Schemas['ImportResponse']> {
    return this.http.post<Schemas['ImportResponse']>(`${admin}/settings/import`, file);
  }

  audit(filter: {
    readonly action?: string;
    readonly actor?: string;
    readonly before?: string;
  }): Observable<Schemas['AuditResponse']> {
    let params = new HttpParams();
    for (const [key, value] of Object.entries(filter)) {
      if (value) {
        params = params.set(key, value);
      }
    }
    return this.http.get<Schemas['AuditResponse']>(`${admin}/audit`, { params });
  }

  /** Releases in a state, or with critical or warning findings (ADR 0060). */
  releases(status?: string, findings = false): Observable<Schemas['ReleasesResponse']> {
    let params = new HttpParams();
    if (status) {
      params = params.set('status', status);
    }
    if (findings) {
      params = params.set('findings', true);
    }
    return this.http.get<Schemas['ReleasesResponse']>(`${admin}/releases`, { params });
  }

  /** What a published release changed the most (ADR 0072). */
  changes(id: string): Observable<Schemas['ReleaseChangesResponse']> {
    return this.http.get<Schemas['ReleaseChangesResponse']>(
      `${admin}/releases/${encodeURIComponent(id)}/changes`,
    );
  }

  command(id: string, body: Schemas['CommandBody']): Observable<Schemas['CommandResponse']> {
    return this.http.post<Schemas['CommandResponse']>(
      `${admin}/releases/${encodeURIComponent(id)}/commands`,
      body,
    );
  }

  /** Supplies the CMS file for a held release that has none (ING-21); ingestion checks it like a download. */
  supply(id: string, file: File): Observable<Schemas['CommandResponse']> {
    const form = new FormData();
    form.append('file', file);
    return this.http.post<Schemas['CommandResponse']>(
      `${admin}/releases/${encodeURIComponent(id)}/import`,
      form,
    );
  }

  sources(): Observable<Schemas['SourcesResponse']> {
    return this.http.get<Schemas['SourcesResponse']>(`${admin}/sources`);
  }

  moveLandingPages(
    dataset: string,
    landingPages: readonly string[],
  ): Observable<Schemas['SourcesResponse']> {
    return this.http.put<Schemas['SourcesResponse']>(
      `${admin}/sources/${encodeURIComponent(dataset)}/landing-pages`,
      { landingPages },
    );
  }

  /**
   * Search the web for a dataset's moved landing page (AI-15): without approved, what would be sent; with it, the
   * candidates checked and the proposal, which waits under mappings.
   */
  locateSource(dataset: string, approved: boolean): Observable<Schemas['LocateSourceResponse']> {
    return this.http.post<Schemas['LocateSourceResponse']>(
      `${admin}/sources/${encodeURIComponent(dataset)}/location-search`,
      { approved },
    );
  }

  /** Ask Foundry to propose a mapping for a release held by a layout change (AI-05). */
  proposeMapping(releaseId: string): Observable<Schemas['MappingProposalResponse']> {
    return this.http.post<Schemas['MappingProposalResponse']>(
      `${admin}/releases/${releaseId}/proposal`,
      {},
    );
  }

  /** CMS documents kept, with how many passages of each newest version changed (AI-06). */
  documents(): Observable<Schemas['DocumentsResponse']> {
    return this.http.get<Schemas['DocumentsResponse']>(`${admin}/documents`);
  }

  analyze(documentId: string): Observable<Schemas['PolicyAnalysisBody']> {
    return this.http.post<Schemas['PolicyAnalysisBody']>(
      `${admin}/documents/${encodeURIComponent(documentId)}/analysis`,
      {},
    );
  }

  policyAnalyses(): Observable<Schemas['PolicyAnalysesResponse']> {
    return this.http.get<Schemas['PolicyAnalysesResponse']>(`${admin}/policy-analyses`);
  }

  /** Sets a reviewed analysis aside; answers with the analyses. */
  dismissAnalysis(id: string): Observable<Schemas['PolicyAnalysesResponse']> {
    return this.http.post<Schemas['PolicyAnalysesResponse']>(
      `${admin}/policy-analyses/${id}/dismiss`,
      {},
    );
  }

  definition(dataset: string): Observable<string> {
    return this.http.get(`${admin}/sources/${encodeURIComponent(dataset)}/definition`, {
      responseType: 'text',
    });
  }

  mappings(): Observable<Schemas['MappingsResponse']> {
    return this.http.get<Schemas['MappingsResponse']>(`${admin}/mappings`);
  }

  editMapping(yaml: string): Observable<Schemas['MappingsResponse']> {
    return this.http.post<Schemas['MappingsResponse']>(`${admin}/mappings`, { yaml });
  }

  /** Tries a waiting definition on a held release (ING-17); ingestion runs it and changes nothing. */
  tryMapping(id: string, releaseId: string): Observable<Schemas['MappingsResponse']> {
    return this.http.post<Schemas['MappingsResponse']>(
      `${admin}/mappings/${encodeURIComponent(id)}/trial`,
      { releaseId },
    );
  }

  decideMapping(id: string, action: 'approve' | 'reject'): Observable<Schemas['MappingsResponse']> {
    return this.http.post<Schemas['MappingsResponse']>(
      `${admin}/mappings/${encodeURIComponent(id)}/decision`,
      { action },
    );
  }

  webhooks(): Observable<Schemas['WebhooksResponse']> {
    return this.http.get<Schemas['WebhooksResponse']>(`${admin}/webhooks`);
  }

  addWebhook(address: string): Observable<Schemas['WebhooksResponse']> {
    return this.http.post<Schemas['WebhooksResponse']>(`${admin}/webhooks`, { address });
  }

  removeWebhook(id: string): Observable<Schemas['WebhooksResponse']> {
    return this.http.delete<Schemas['WebhooksResponse']>(
      `${admin}/webhooks/${encodeURIComponent(id)}`,
    );
  }

  testWebhook(id: string): Observable<Schemas['WebhookTestResponse']> {
    return this.http.post<Schemas['WebhookTestResponse']>(
      `${admin}/webhooks/${encodeURIComponent(id)}/test`,
      null,
    );
  }

  roles(): Observable<Schemas['RoleList']> {
    return this.http.get<Schemas['RoleList']>(`${admin}/roles`);
  }

  licenses(): Observable<Schemas['LicensesBody']> {
    return this.http.get<Schemas['LicensesBody']>(`${admin}/licenses`);
  }

  acceptLicenses(body: Schemas['LicenseChoicesBody']): Observable<Schemas['LicensesBody']> {
    return this.http.post<Schemas['LicensesBody']>(`${admin}/licenses/acceptances`, body);
  }

  withdrawLicense(license: string): Observable<Schemas['LicensesBody']> {
    return this.http.delete<Schemas['LicensesBody']>(
      `${admin}/licenses/${encodeURIComponent(license)}/acceptance`,
    );
  }

  cpt(): Observable<Schemas['CptBody']> {
    return this.http.get<Schemas['CptBody']>(`${admin}/cpt`);
  }

  accept(body: Schemas['AcceptanceBody']): Observable<Schemas['CptBody']> {
    return this.http.post<Schemas['CptBody']>(`${admin}/cpt/acceptance`, body);
  }

  withdraw(): Observable<Schemas['CptBody']> {
    return this.http.delete<Schemas['CptBody']>(`${admin}/cpt/acceptance`);
  }

  channels(channels: Schemas['CptChannels']): Observable<Schemas['CptBody']> {
    return this.http.put<Schemas['CptBody']>(`${admin}/cpt/channels`, channels);
  }

  attestAi(destination: string, confirmed: string): Observable<Schemas['CptBody']> {
    return this.http.post<Schemas['CptBody']>(`${admin}/cpt/ai`, { destination, confirmed });
  }

  withdrawAi(destination: string): Observable<Schemas['CptBody']> {
    return this.http.delete<Schemas['CptBody']>(
      `${admin}/cpt/ai/${encodeURIComponent(destination)}`,
    );
  }

  upload(file: File, editionYear: number): Observable<Schemas['CptBody']> {
    const form = new FormData();
    form.append('file', file);
    form.append('editionYear', String(editionYear));
    return this.http.post<Schemas['CptBody']>(`${admin}/cpt/uploads`, form);
  }

  paymentModifiers(): Observable<Schemas['PaymentModifiersBody']> {
    return this.http.get<Schemas['PaymentModifiersBody']>(`${admin}/cpt/payment-modifiers`);
  }

  confirmPaymentModifiers(
    modifiers: Record<string, readonly string[]>,
    seen: Record<string, readonly string[]>,
    version: string,
  ): Observable<Schemas['PaymentModifiersBody']> {
    return this.http.put<Schemas['PaymentModifiersBody']>(`${admin}/cpt/payment-modifiers`, {
      modifiers,
      seen,
      version,
    });
  }

  remove(confirmation: string): Observable<Schemas['CptBody']> {
    return this.http.post<Schemas['CptBody']>(`${admin}/cpt/removal`, { confirmation });
  }
}
