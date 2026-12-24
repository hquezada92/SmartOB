import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import { AuditLogResponse, PagedResult, UserProfileResponse } from './api.models';

@Injectable({ providedIn: 'root' })
export class AdminApiService {
  private readonly http = inject(HttpClient);

  listUsers(page = 1, pageSize = 50): Observable<PagedResult<UserProfileResponse>> {
    const params = new HttpParams().set('page', page).set('pageSize', pageSize);
    return this.http.get<PagedResult<UserProfileResponse>>(`${environment.apiUrl}/api/v1/users`, { params });
  }

  createUser(body: { email: string; fullName: string; password: string; role: string }): Observable<UserProfileResponse> {
    return this.http.post<UserProfileResponse>(`${environment.apiUrl}/api/v1/users`, body);
  }

  setUserStatus(id: string, isActive: boolean): Observable<UserProfileResponse> {
    return this.http.patch<UserProfileResponse>(`${environment.apiUrl}/api/v1/users/${id}/status`, { isActive });
  }

  listAuditLogs(page = 1, pageSize = 30, entityType?: string): Observable<PagedResult<AuditLogResponse>> {
    let params = new HttpParams().set('page', page).set('pageSize', pageSize);
    if (entityType) {
      params = params.set('entityType', entityType);
    }
    return this.http.get<PagedResult<AuditLogResponse>>(`${environment.apiUrl}/api/v1/audit-logs`, { params });
  }
}
