import { HttpErrorResponse, HttpHandlerFn, HttpRequest } from '@angular/common/http';
import { inject } from '@angular/core';
import { Router } from '@angular/router';
import { catchError, switchMap, throwError } from 'rxjs';
import { AuthService } from './auth.service';

export const authInterceptor = (req: HttpRequest<unknown>, next: HttpHandlerFn) => {
  const auth = inject(AuthService);
  const router = inject(Router);
  const isAuthEndpoint = req.url.includes('/api/v1/auth/');

  let request = req;
  if (auth.accessToken && !isAuthEndpoint) {
    request = req.clone({ setHeaders: { Authorization: `Bearer ${auth.accessToken}` } });
  }

  return next(request).pipe(
    catchError((error: unknown) => {
      if (error instanceof HttpErrorResponse && error.status === 401 && !isAuthEndpoint && auth.refreshToken) {
        return auth.refresh().pipe(
          switchMap((tokens) => {
            auth.handleLogin(tokens);
            return next(req.clone({ setHeaders: { Authorization: `Bearer ${tokens.accessToken}` } }));
          }),
          catchError(() => {
            auth.clear();
            void router.navigate(['/login']);
            return throwError(() => error);
          }),
        );
      }
      return throwError(() => error);
    }),
  );
};
