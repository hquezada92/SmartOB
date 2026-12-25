import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import { AiProviderResponse, CreateAiProviderRequest, PagedResult } from './api.models';

@Injectable({ providedIn: 'root' })
export class AiProvidersApiService {
  private readonly http = inject(HttpClient);
  private readonly base = `${environment.apiUrl}/api/v1/ai-providers`;

  list(page = 1, pageSize = 50): Observable<PagedResult<AiProviderResponse>> {
    const params = new HttpParams().set('page', page).set('pageSize', pageSize);
    return this.http.get<PagedResult<AiProviderResponse>>(this.base, { params });
  }

  create(req: CreateAiProviderRequest): Observable<AiProviderResponse> {
    return this.http.post<AiProviderResponse>(this.base, req);
  }

  update(
    id: string,
    req: { name: string; providerKind: string; baseUrl?: string | null; modelName: string; apiKey?: string | null; maxParallelStores?: number },
  ): Observable<AiProviderResponse> {
    return this.http.put<AiProviderResponse>(`${this.base}/${id}`, req);
  }

  updateSearchSettings(
    id: string,
    maxParallelStores: number,
    catalogCacheTtlHours: number,
  ): Observable<AiProviderResponse> {
    return this.http.patch<AiProviderResponse>(`${this.base}/${id}/search-settings`, {
      maxParallelStores,
      catalogCacheTtlHours,
    });
  }

  listModels(id: string): Observable<string[]> {
    return this.http.get<string[]>(`${this.base}/${id}/models`);
  }

  activate(id: string): Observable<AiProviderResponse> {
    return this.http.post<AiProviderResponse>(`${this.base}/${id}/activate`, {});
  }

  checkStatus(id: string): Observable<AiProviderResponse> {
    return this.http.post<AiProviderResponse>(`${this.base}/${id}/check-status`, {});
  }

  delete(id: string): Observable<void> {
    return this.http.delete<void>(`${this.base}/${id}`);
  }
}
