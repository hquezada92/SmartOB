import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import {
  OrderDetailResponse,
  OrderItemResponse,
  OrderStatus,
  OrderSummaryResponse,
  PagedResult,
  SecondaryMatchStrategy,
} from './api.models';

@Injectable({ providedIn: 'root' })
export class OrdersApiService {
  private readonly http = inject(HttpClient);
  private readonly base = `${environment.apiUrl}/api/v1/orders`;

  list(status?: OrderStatus | '', countryCode?: string, page = 1, pageSize = 20): Observable<PagedResult<OrderSummaryResponse>> {
    let params = new HttpParams().set('page', page).set('pageSize', pageSize);
    if (status) {
      params = params.set('status', status);
    }
    if (countryCode) {
      params = params.set('countryCode', countryCode);
    }
    return this.http.get<PagedResult<OrderSummaryResponse>>(this.base, { params });
  }

  get(id: string): Observable<OrderDetailResponse> {
    return this.http.get<OrderDetailResponse>(`${this.base}/${id}`);
  }

  create(body: {
    title: string;
    countryCode: string;
    notes?: string | null;
    secondaryMatchPreference: SecondaryMatchStrategy;
    autoPurchaseOnApproval: boolean;
  }): Observable<OrderDetailResponse> {
    return this.http.post<OrderDetailResponse>(this.base, body);
  }

  addItem(
    orderId: string,
    body: {
      itemName: string;
      description?: string | null;
      quantity: number;
      secondaryMatchOverride?: SecondaryMatchStrategy | null;
    },
  ): Observable<OrderItemResponse> {
    return this.http.post<OrderItemResponse>(`${this.base}/${orderId}/items`, body);
  }

  removeItem(orderId: string, itemId: string): Observable<void> {
    return this.http.delete<void>(`${this.base}/${orderId}/items/${itemId}`);
  }

  uploadPhoto(orderId: string, itemId: string, file: File): Observable<OrderItemResponse> {
    const form = new FormData();
    form.append('file', file, file.name);
    return this.http.post<OrderItemResponse>(`${this.base}/${orderId}/items/${itemId}/photo`, form);
  }

  downloadPhoto(orderId: string, itemId: string): Observable<Blob> {
    return this.http.get(`${this.base}/${orderId}/items/${itemId}/photo`, { responseType: 'blob' });
  }

  runLookup(
    orderId: string,
    itemId: string,
    secondaryStrategyOverride?: SecondaryMatchStrategy | null,
    storeConfigId?: string | null,
  ): Observable<OrderItemResponse> {
    return this.http.post<OrderItemResponse>(`${this.base}/${orderId}/items/${itemId}/lookup`, {
      secondaryStrategyOverride: secondaryStrategyOverride ?? null,
      storeConfigId: storeConfigId || null,
    });
  }

  selectMatch(orderId: string, itemId: string, matchId: string): Observable<OrderDetailResponse> {
    return this.http.post<OrderDetailResponse>(`${this.base}/${orderId}/items/${itemId}/select-match`, { matchId });
  }

  addManualMatch(
    orderId: string,
    itemId: string,
    body: {
      storeConfigId: string;
      productTitle: string;
      productSku?: string | null;
      productUrl: string;
      price: number;
      currencyCode?: string;
      notes?: string | null;
      selectImmediately?: boolean;
    },
  ): Observable<OrderDetailResponse> {
    return this.http.post<OrderDetailResponse>(`${this.base}/${orderId}/items/${itemId}/matches/manual`, {
      ...body,
      currencyCode: body.currencyCode ?? 'USD',
      selectImmediately: body.selectImmediately ?? true,
    });
  }

  submit(orderId: string): Observable<OrderDetailResponse> {
    return this.http.post<OrderDetailResponse>(`${this.base}/${orderId}/submit`, {});
  }

  approve(orderId: string, reviewNotes?: string | null, executeAutoPurchase?: boolean): Observable<OrderDetailResponse> {
    return this.http.post<OrderDetailResponse>(`${this.base}/${orderId}/approve`, {
      reviewNotes: reviewNotes ?? null,
      executeAutoPurchase: executeAutoPurchase ?? null,
    });
  }

  reject(orderId: string, reviewNotes: string): Observable<OrderDetailResponse> {
    return this.http.post<OrderDetailResponse>(`${this.base}/${orderId}/reject`, { reviewNotes });
  }

  triggerPurchase(orderId: string): Observable<OrderDetailResponse> {
    return this.http.post<OrderDetailResponse>(`${this.base}/${orderId}/purchase`, {});
  }
}
