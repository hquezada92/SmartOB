import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import { CountryResponse, CreateStoreRequest, PagedResult, StoreResponse } from './api.models';

@Injectable({ providedIn: 'root' })
export class StoresApiService {
  private readonly http = inject(HttpClient);
  private readonly countriesBase = `${environment.apiUrl}/api/v1/countries`;
  private readonly storesBase = `${environment.apiUrl}/api/v1/stores`;

  listCountries(): Observable<CountryResponse[]> {
    return this.http.get<CountryResponse[]>(this.countriesBase);
  }

  listStores(countryCode?: string, page = 1, pageSize = 50): Observable<PagedResult<StoreResponse>> {
    let params = new HttpParams().set('page', page).set('pageSize', pageSize);
    if (countryCode) {
      params = params.set('countryCode', countryCode);
    }
    return this.http.get<PagedResult<StoreResponse>>(this.storesBase, { params });
  }

  createStore(req: CreateStoreRequest): Observable<StoreResponse> {
    return this.http.post<StoreResponse>(this.storesBase, req);
  }

  updateStore(id: string, req: CreateStoreRequest & { clearCredentials?: boolean }): Observable<StoreResponse> {
    return this.http.put<StoreResponse>(`${this.storesBase}/${id}`, req);
  }

  reorderPriorities(items: { storeId: string; lookupPriority: number }[]): Observable<void> {
    return this.http.put<void>(`${this.storesBase}/priorities`, { items });
  }

  deleteStore(id: string): Observable<void> {
    return this.http.delete<void>(`${this.storesBase}/${id}`);
  }
}
