import { Component, computed, inject } from '@angular/core';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { AuthService } from '../auth/auth.service';
import { I18nService } from '../i18n/i18n.service';
import { ThemeService } from '../theme/theme.service';
import { TranslatePipe } from '../../shared/pipes/translate.pipe';

interface NavItem {
  path: string;
  labelKey: string;
  key: 'home' | 'orders' | 'stores' | 'ai' | 'users' | 'audit';
  exact?: boolean;
  roles: string[];
}

const ALL_NAV_ITEMS: NavItem[] = [
  { path: '/', labelKey: 'nav.dashboard', key: 'home', exact: true, roles: ['AppAdmin', 'TenantAdmin', 'Approver', 'Technician'] },
  { path: '/orders', labelKey: 'nav.orders', key: 'orders', roles: ['AppAdmin', 'TenantAdmin', 'Approver', 'Technician'] },
  { path: '/stores', labelKey: 'nav.stores', key: 'stores', roles: ['AppAdmin', 'TenantAdmin', 'Approver', 'Technician'] },
  { path: '/ai-providers', labelKey: 'nav.aiProviders', key: 'ai', roles: ['AppAdmin', 'TenantAdmin', 'Approver', 'Technician'] },
  { path: '/admin/users', labelKey: 'nav.users', key: 'users', roles: ['AppAdmin', 'TenantAdmin'] },
  { path: '/admin/audit-logs', labelKey: 'nav.auditLogs', key: 'audit', roles: ['AppAdmin', 'TenantAdmin'] },
];

@Component({
  selector: 'app-shell',
  standalone: true,
  imports: [RouterOutlet, RouterLink, RouterLinkActive, TranslatePipe],
  template: `
    <a class="skip-link" href="#main-content">{{ 'nav.skipToMain' | t }}</a>

    <div class="shell">
      <aside class="sidebar" aria-label="Primary navigation">
        <div class="brand">
          <span class="brand-mark" aria-hidden="true">SB</span>
          <div>
            <div class="brand-name" translate="no">{{ 'app.name' | t }}</div>
            <div class="brand-sub">{{ 'app.tagline' | t }}</div>
          </div>
        </div>

        <nav class="nav-list">
          @for (item of visibleNav(); track item.path) {
            <a
              [routerLink]="item.path"
              routerLinkActive="active"
              [routerLinkActiveOptions]="{ exact: !!item.exact }"
              class="nav-link"
            >
              <span>{{ item.labelKey | t }}</span>
            </a>
          }
        </nav>

        <div class="sidebar-footer">
          <div class="user-card">
            <div class="user-name">{{ auth.user()?.name || auth.user()?.email }}</div>
            <div class="muted">{{ auth.user()?.roles?.join(', ') }}</div>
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
            <button type="button" class="btn btn-secondary btn-sm" (click)="auth.logout()" data-testid="logout-btn">
              {{ 'nav.logout' | t }}
            </button>
          </div>
        </div>
      </aside>

      <div class="main-wrap">
        <header class="mobile-header">
          <div class="row">
            <span class="brand-mark brand-mark-sm" aria-hidden="true">SB</span>
            <strong translate="no">SmartOB</strong>
            <span class="badge badge-brand">{{ auth.user()?.roles?.[0] }}</span>
          </div>
          <div class="row">
            @for (lang of i18n.selectableLocales(); track lang.code) {
              <button
                type="button"
                class="btn btn-secondary btn-sm"
                [attr.aria-label]="'Switch language to ' + lang.nativeLabel"
                (click)="i18n.setLocale(lang.code)"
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
              >
                {{ ('theme.' + mode) | t }}
              </button>
            }
            <button type="button" class="btn btn-secondary btn-sm" aria-label="Sign out" (click)="auth.logout()">
              {{ 'nav.logout' | t }}
            </button>
          </div>
        </header>

        <main id="main-content" class="content" tabindex="-1">
          <router-outlet />
        </main>

        <nav class="mobile-nav" aria-label="Mobile navigation">
          @for (item of visibleNav().slice(0, 5); track item.path) {
            <a
              [routerLink]="item.path"
              routerLinkActive="active"
              [routerLinkActiveOptions]="{ exact: !!item.exact }"
              class="mobile-nav-item"
            >
              <span>{{ item.labelKey | t }}</span>
            </a>
          }
        </nav>
      </div>
    </div>
  `,
  styles: `
    .shell {
      display: flex;
      min-height: 100vh;
    }
    .sidebar {
      width: 248px;
      background: var(--bg-surface);
      border-right: 1px solid var(--border-subtle);
      display: flex;
      flex-direction: column;
      padding: 1.15rem 0.9rem;
      position: sticky;
      top: 0;
      height: 100vh;
    }
    .brand {
      display: flex;
      align-items: center;
      gap: 0.7rem;
      padding: 0.25rem 0.45rem 1.15rem;
      border-bottom: 1px solid var(--border-subtle);
    }
    .brand-mark {
      width: 36px;
      height: 36px;
      border-radius: 6px;
      background: var(--brand);
      color: #ffffff;
      font-family: var(--font-display);
      font-weight: 700;
      font-size: 0.95rem;
      display: inline-flex;
      align-items: center;
      justify-content: center;
      flex-shrink: 0;
    }
    .brand-mark-sm {
      width: 28px;
      height: 28px;
      font-size: 0.78rem;
    }
    .brand-name { font-family: var(--font-display); font-weight: 700; font-size: 1.1rem; }
    .brand-sub { font-size: 0.78rem; color: var(--text-secondary); }
    .nav-list {
      display: flex;
      flex-direction: column;
      gap: 0.25rem;
      margin-top: 1rem;
      flex: 1;
    }
    .nav-link {
      display: flex;
      align-items: center;
      padding: 0.65rem 0.85rem;
      border-radius: var(--radius-sm);
      color: var(--text-primary);
      font-weight: 600;
      font-size: 0.92rem;
      border-left: 3px solid transparent;
    }
    .nav-link:hover {
      background: var(--bg-subtle);
      text-decoration: none;
    }
    .nav-link.active {
      background: var(--brand-soft);
      color: var(--brand);
      border-left-color: var(--brand);
    }
    .sidebar-footer {
      border-top: 1px solid var(--border-subtle);
      padding-top: 0.9rem;
      display: flex;
      flex-direction: column;
      gap: 0.65rem;
    }
    .user-name { font-weight: 700; font-size: 0.88rem; word-break: break-word; }
    .main-wrap {
      flex: 1;
      display: flex;
      flex-direction: column;
      min-width: 0;
    }
    .content {
      flex: 1;
      padding: 1.5rem;
      max-width: 1180px;
      width: 100%;
      margin: 0 auto;
    }
    .mobile-header, .mobile-nav { display: none; }

    @media (max-width: 820px) {
      .sidebar { display: none; }
      .mobile-header {
        display: flex;
        align-items: center;
        justify-content: space-between;
        padding: 0.65rem 0.9rem;
        background: var(--bg-surface);
        border-bottom: 1px solid var(--border-subtle);
        position: sticky;
        top: 0;
        z-index: 40;
      }
      .content {
        padding: 1rem 0.85rem 5.4rem;
      }
      .mobile-nav {
        display: grid;
        grid-auto-flow: column;
        grid-auto-columns: 1fr;
        position: fixed;
        left: 0;
        right: 0;
        bottom: 0;
        background: var(--bg-surface);
        border-top: 1px solid var(--border-subtle);
        padding: 0.45rem 0.25rem calc(0.45rem + env(safe-area-inset-bottom));
        z-index: 50;
      }
      .mobile-nav-item {
        display: flex;
        align-items: center;
        justify-content: center;
        min-height: 40px;
        font-size: 0.78rem;
        font-weight: 600;
        color: var(--text-secondary);
        border-top: 2px solid transparent;
      }
      .mobile-nav-item.active {
        color: var(--brand);
        border-top-color: var(--brand);
      }
    }
  `,
})
export class ShellComponent {
  readonly auth = inject(AuthService);
  readonly i18n = inject(I18nService);
  readonly theme = inject(ThemeService);

  readonly visibleNav = computed(() => {
    const _user = this.auth.user();
    if (!_user) {
      return [];
    }
    return ALL_NAV_ITEMS.filter((item) => this.auth.hasRole(...item.roles));
  });
}
