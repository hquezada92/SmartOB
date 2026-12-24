import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { authInterceptor } from './auth.interceptor';
import { AuthService } from './auth.service';

function makeToken(sub: string): string {
  const header = btoa(JSON.stringify({ alg: 'HS256' }));
  const body = btoa(JSON.stringify({ sub, role: 'Technician', exp: Math.floor(Date.now() / 1000) + 3600 }));
  return `${header}.${body}.sig`;
}

describe('authInterceptor', () => {
  let http: HttpClient;
  let httpMock: HttpTestingController;
  let auth: AuthService;

  beforeEach(() => {
    localStorage.clear();
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: 'login', children: [] }]),
        provideHttpClient(withInterceptors([authInterceptor])),
        provideHttpClientTesting(),
      ],
    });
    http = TestBed.inject(HttpClient);
    httpMock = TestBed.inject(HttpTestingController);
    auth = TestBed.inject(AuthService);
  });

  afterEach(() => {
    httpMock.verify();
    localStorage.clear();
  });

  it('attaches bearer header and transparently refreshes on 401', () => {
    const initialToken = makeToken('user-1');
    const refreshedToken = makeToken('user-1-refreshed');

    auth.handleLogin({
      accessToken: initialToken,
      accessTokenExpiresAt: '',
      refreshToken: 'refresh-1',
      refreshTokenExpiresAt: '',
      userId: 'user-1',
      email: 'tech@demo.smartob.local',
      fullName: 'Tech',
      tenantId: 't-1',
      roles: ['Technician'],
    });

    let result: unknown;
    http.get('/api/v1/orders').subscribe((res) => (result = res));

    const first = httpMock.expectOne('/api/v1/orders');
    expect(first.request.headers.get('Authorization')).toBe(`Bearer ${initialToken}`);
    first.flush({}, { status: 401, statusText: 'Unauthorized' });

    const refresh = httpMock.expectOne('/api/v1/auth/refresh');
    expect(refresh.request.body).toEqual({ refreshToken: 'refresh-1' });
    refresh.flush({
      accessToken: refreshedToken,
      accessTokenExpiresAt: '',
      refreshToken: 'refresh-2',
      refreshTokenExpiresAt: '',
      userId: 'user-1',
      email: 'tech@demo.smartob.local',
      fullName: 'Tech',
      tenantId: 't-1',
      roles: ['Technician'],
    });

    const retried = httpMock.expectOne('/api/v1/orders');
    expect(retried.request.headers.get('Authorization')).toBe(`Bearer ${refreshedToken}`);
    retried.flush({ items: [] });

    expect(result).toEqual({ items: [] });
  });
});
