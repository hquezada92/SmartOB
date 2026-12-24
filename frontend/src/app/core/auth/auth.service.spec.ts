import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { AuthService } from './auth.service';

function makeJwt(payload: Record<string, unknown>): string {
  const header = btoa(JSON.stringify({ alg: 'HS256', typ: 'JWT' }));
  const body = btoa(JSON.stringify(payload)).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
  return `${header}.${body}.sig`;
}

describe('AuthService', () => {
  let service: AuthService;
  let httpMock: HttpTestingController;

  beforeEach(() => {
    localStorage.clear();
    TestBed.configureTestingModule({
      providers: [provideRouter([{ path: 'login', children: [] }]), provideHttpClient(), provideHttpClientTesting()],
    });
    service = TestBed.inject(AuthService);
    httpMock = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    httpMock.verify();
    localStorage.clear();
  });

  it('decodes ASP.NET JWT claims including roles and tenant_id', () => {
    const token = makeJwt({
      sub: 'u-1',
      email: 'approver@demo.smartob.local',
      full_name: 'Demo Approver',
      tenant_id: 't-100',
      'http://schemas.microsoft.com/ws/2008/06/identity/claims/role': ['Approver', 'Technician'],
      exp: Math.floor(Date.now() / 1000) + 3600,
    });

    service.handleLogin({
      accessToken: token,
      accessTokenExpiresAt: new Date(Date.now() + 3600_000).toISOString(),
      refreshToken: 'rt-1',
      refreshTokenExpiresAt: new Date(Date.now() + 86400_000).toISOString(),
      userId: 'u-1',
      email: 'approver@demo.smartob.local',
      fullName: 'Demo Approver',
      tenantId: 't-100',
      roles: ['Approver', 'Technician'],
    });

    expect(service.isAuthenticated()).toBe(true);
    expect(service.user()?.tenantId).toBe('t-100');
    expect(service.hasRole('Approver')).toBe(true);
    expect(service.hasRole('AppAdmin')).toBe(false);
  });

  it('rejects expired tokens', () => {
    const expired = makeJwt({
      sub: 'u-1',
      exp: Math.floor(Date.now() / 1000) - 60,
    });

    expect(service.decode(expired)).toBeNull();
  });

  it('calls logout endpoint and clears tokens', () => {
    const token = makeJwt({ sub: 'u-1', role: 'Technician', exp: Math.floor(Date.now() / 1000) + 3600 });
    service.handleLogin({
      accessToken: token,
      accessTokenExpiresAt: '',
      refreshToken: 'rt-logout',
      refreshTokenExpiresAt: '',
      userId: 'u-1',
      email: 'tech@demo.smartob.local',
      fullName: 'Tech',
      tenantId: 't-1',
      roles: ['Technician'],
    });

    service.logout();

    const req = httpMock.expectOne('/api/v1/auth/logout');
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({ refreshToken: 'rt-logout' });
    req.flush(null, { status: 204, statusText: 'No Content' });

    expect(service.isAuthenticated()).toBe(false);
    expect(service.accessToken).toBeNull();
  });
});
