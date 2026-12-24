import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router } from '@angular/router';
import { environment } from '../../../environments/environment';
import { AuthService } from '../../core/auth/auth.service';
import { I18nService } from '../../core/i18n/i18n.service';
import { ThemeService } from '../../core/theme/theme.service';
import { TranslatePipe } from '../../shared/pipes/translate.pipe';

interface DemoAccount {
  role: string;
  email: string;
  note: string;
}

const DEV_DEMO_PASSWORD = 'SmartOB!Dev123';
const DEV_DEMO_ACCOUNTS: DemoAccount[] = [
  { role: 'Technician', email: 'tech@demo.smartob.local', note: 'Create orders, upload photos, run AI lookup' },
  { role: 'Approver', email: 'approver@demo.smartob.local', note: 'Review totals, switch matches, approve & auto-purchase' },
  { role: 'TenantAdmin', email: 'admin@demo.smartob.local', note: 'Manage AI APIs, stores, users & audit log' },
  { role: 'AppAdmin', email: 'appadmin@smartob.local', note: 'Platform tenant management' },
];

@Component({
  selector: 'app-login',
  standalone: true,
  imports: [FormsModule, TranslatePipe],
  template: `
    <div class="login-page">
      <div class="login-card card">
        <div class="between" style="margin-bottom: 1rem;">
          <div class="row">
            <span class="brand-mark" aria-hidden="true">SB</span>
            <strong translate="no">SmartOB</strong>
          </div>
          <div class="row">
            @for (lang of i18n.selectableLocales(); track lang.code) {
              <button
                type="button"
                class="btn btn-secondary btn-sm"
                [attr.aria-label]="'Switch language to ' + lang.nativeLabel"
                (click)="i18n.setLocale(lang.code)"
                data-testid="toggle-lang"
              >
                {{ lang.nativeLabel }}
              </button>
            }
            @for (mode of theme.selectableThemes(); track mode) {
              <button
                type="button"
                class="btn btn-secondary btn-sm"
                [attr.aria-label]="('theme.switchTo.' + mode) | t"
                (click)="theme.setTheme(mode)"
                data-testid="toggle-theme"
              >
                {{ ('theme.' + mode) | t }}
              </button>
            }
          </div>
        </div>

        <h1 style="margin: 0 0 0.35rem; font-size: 1.4rem;">{{ 'auth.title' | t }}</h1>
        <p class="muted" style="margin: 0 0 1.25rem;">{{ 'auth.subtitle' | t }}</p>

        @if (error()) {
          <div class="error-banner" role="alert" data-testid="login-error">{{ error() }}</div>
        }

        <form (ngSubmit)="submit()">
          <div class="field">
            <label for="email">{{ 'auth.email' | t }}</label>
            <input
              id="email"
              name="email"
              type="email"
              class="input"
              required
              spellcheck="false"
              autocomplete="email"
              [(ngModel)]="email"
              placeholder="tech@demo.smartob.local…"
            />
          </div>

          <div class="field">
            <label for="password">{{ 'auth.password' | t }}</label>
            <input
              id="password"
              name="password"
              type="password"
              class="input"
              required
              autocomplete="current-password"
              [(ngModel)]="password"
            />
          </div>

          <button type="submit" class="btn btn-primary" style="width: 100%;" [disabled]="submitting()" data-testid="login-submit">
            {{ submitting() ? ('auth.signingIn' | t) : ('auth.submit' | t) }}
          </button>
        </form>

        @if (!isProduction) {
          <section class="demo-panel" aria-label="Development test accounts">
            <div class="between" style="margin-bottom: 0.5rem;">
              <strong style="font-size: 0.84rem;">Test Accounts (Dev Only)</strong>
              <span class="muted" style="font-size: 0.78rem;">
                Password: <code translate="no">{{ demoPassword }}</code>
              </span>
            </div>
            <div class="demo-list">
              @for (acc of demoAccounts; track acc.email) {
                <button
                  type="button"
                  class="demo-item"
                  (click)="fillDemo(acc)"
                  [attr.aria-label]="'Fill ' + acc.role + ' test account'"
                >
                  <div class="between">
                    <span class="badge badge-brand">{{ acc.role }}</span>
                    <code translate="no" class="demo-email">{{ acc.email }}</code>
                  </div>
                  <div class="muted" style="font-size: 0.76rem; margin-top: 0.2rem; text-align: left;">{{ acc.note }}</div>
                </button>
              }
            </div>
          </section>
        }
      </div>
    </div>
  `,
  styles: `
    .login-page {
      min-height: 100vh;
      display: flex;
      align-items: center;
      justify-content: center;
      padding: 1rem;
    }
    .login-card {
      width: 100%;
      max-width: 440px;
      padding: 1.6rem;
      box-shadow: var(--shadow-md);
    }
    .brand-mark {
      width: 32px;
      height: 32px;
      border-radius: 6px;
      background: var(--brand);
      color: #ffffff;
      font-family: var(--font-display);
      font-weight: 700;
      font-size: 0.85rem;
      display: inline-flex;
      align-items: center;
      justify-content: center;
    }
    .demo-panel {
      margin-top: 1.25rem;
      padding-top: 1rem;
      border-top: 1px solid var(--border-subtle);
    }
    .demo-list {
      display: flex;
      flex-direction: column;
      gap: 0.45rem;
    }
    .demo-item {
      width: 100%;
      padding: 0.55rem 0.7rem;
      border-radius: var(--radius-sm);
      border: 1px solid var(--border-subtle);
      background: var(--bg-page);
      color: var(--text-primary);
      font-family: var(--font-body);
      cursor: pointer;
      transition: border-color 0.14s ease, background-color 0.14s ease;
    }
    .demo-item:hover {
      border-color: var(--brand);
      background: var(--brand-soft);
    }
    .demo-email {
      font-size: 0.78rem;
      color: var(--text-primary);
    }
  `,
})
export class LoginComponent {
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  readonly i18n = inject(I18nService);
  readonly theme = inject(ThemeService);

  readonly isProduction = environment.production;
  readonly demoPassword = DEV_DEMO_PASSWORD;
  readonly demoAccounts = DEV_DEMO_ACCOUNTS;

  email = '';
  password = '';
  readonly submitting = signal(false);
  readonly error = signal<string | null>(null);

  fillDemo(account: DemoAccount): void {
    this.email = account.email;
    this.password = DEV_DEMO_PASSWORD;
    this.error.set(null);
  }

  submit(): void {
    if (!this.email.trim() || !this.password) {
      return;
    }
    this.submitting.set(true);
    this.error.set(null);

    this.auth.login(this.email.trim(), this.password).subscribe({
      next: () => {
        this.submitting.set(false);
        void this.router.navigate(['/']);
      },
      error: () => {
        this.submitting.set(false);
        this.error.set(this.i18n.translate('auth.invalid'));
      },
    });
  }
}
