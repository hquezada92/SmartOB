import { HttpClient } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { Observable, tap } from 'rxjs';
import { environment } from '../../../environments/environment';

export interface AuthTokenResponse {
  accessToken: string;
  accessTokenExpiresAt: string;
  refreshToken: string;
  refreshTokenExpiresAt: string;
  userId: string;
  email: string;
  fullName: string;
  tenantId: string | null;
  roles: string[];
}

export interface UserClaims {
  userId: string;
  name: string;
  email: string;
  tenantId: string | null;
  roles: string[];
}

const ACCESS_KEY = 'smartob_access_token';
const REFRESH_KEY = 'smartob_refresh_token';
const ROLE_CLAIM = 'http://schemas.microsoft.com/ws/2008/06/identity/claims/role';
const ID_CLAIM = 'http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier';
const EMAIL_CLAIM = 'http://schemas.xmlsoap.org/ws/2005/05/identity/claims/emailaddress';

@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly claims = signal<UserClaims | null>(this.readClaims());

  readonly user = this.claims.asReadonly();
  readonly isAuthenticated = computed(() => this.claims() !== null);

  get accessToken(): string | null {
    return localStorage.getItem(ACCESS_KEY);
  }

  get refreshToken(): string | null {
    return localStorage.getItem(REFRESH_KEY);
  }

  hasRole(...roles: string[]): boolean {
    const c = this.claims();
    return !!c && roles.some((r) => c.roles.includes(r));
  }

  login(email: string, password: string): Observable<AuthTokenResponse> {
    return this.http
      .post<AuthTokenResponse>(`${environment.apiUrl}/api/v1/auth/login`, { email, password })
      .pipe(tap((tokens) => this.handleLogin(tokens)));
  }

  refresh(): Observable<AuthTokenResponse> {
    return this.http.post<AuthTokenResponse>(`${environment.apiUrl}/api/v1/auth/refresh`, {
      refreshToken: this.refreshToken ?? '',
    });
  }

  handleLogin(tokens: AuthTokenResponse): void {
    localStorage.setItem(ACCESS_KEY, tokens.accessToken);
    localStorage.setItem(REFRESH_KEY, tokens.refreshToken);
    const decoded = this.decode(tokens.accessToken);
    this.claims.set(
      decoded ?? {
        userId: tokens.userId,
        name: tokens.fullName,
        email: tokens.email,
        tenantId: tokens.tenantId,
        roles: tokens.roles ?? [],
      },
    );
  }

  logout(): void {
    const refresh = this.refreshToken;
    if (refresh && this.accessToken) {
      this.http
        .post(`${environment.apiUrl}/api/v1/auth/logout`, { refreshToken: refresh })
        .subscribe({ error: () => void 0 });
    }
    this.clear();
    void this.router.navigate(['/login']);
  }

  clear(): void {
    localStorage.removeItem(ACCESS_KEY);
    localStorage.removeItem(REFRESH_KEY);
    this.claims.set(null);
  }

  private readClaims(): UserClaims | null {
    const token = this.accessToken;
    if (!token) {
      return null;
    }
    const decoded = this.decode(token);
    if (!decoded) {
      localStorage.removeItem(ACCESS_KEY);
      return null;
    }
    return decoded;
  }

  decode(token: string): UserClaims | null {
    try {
      const parts = token.split('.');
      if (parts.length < 2) {
        return null;
      }
      const base64 = parts[1].replace(/-/g, '+').replace(/_/g, '/');
      const padded = base64.padEnd(base64.length + ((4 - (base64.length % 4)) % 4), '=');
      const payload = JSON.parse(atob(padded)) as Record<string, unknown>;
      if (typeof payload['exp'] === 'number' && payload['exp'] * 1000 < Date.now()) {
        return null;
      }
      const rawRoles = payload[ROLE_CLAIM] ?? payload['role'];
      const roles: string[] = Array.isArray(rawRoles)
        ? rawRoles.map(String)
        : rawRoles
          ? [String(rawRoles)]
          : [];
      return {
        userId: String(payload[ID_CLAIM] ?? payload['sub'] ?? ''),
        name: String(payload['full_name'] ?? payload['name'] ?? ''),
        email: String(payload[EMAIL_CLAIM] ?? payload['email'] ?? ''),
        tenantId: payload['tenant_id'] ? String(payload['tenant_id']) : null,
        roles,
      };
    } catch {
      return null;
    }
  }
}
