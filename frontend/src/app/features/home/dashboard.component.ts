import { CurrencyPipe, DatePipe } from '@angular/common';
import { Component, OnInit, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { AiProvidersApiService } from '../../core/api/ai-providers-api.service';
import { AiProviderResponse, OrderSummaryResponse } from '../../core/api/api.models';
import { OrdersApiService } from '../../core/api/orders-api.service';
import { StoresApiService } from '../../core/api/stores-api.service';
import { AuthService } from '../../core/auth/auth.service';
import { TranslatePipe } from '../../shared/pipes/translate.pipe';

@Component({
  selector: 'app-dashboard',
  standalone: true,
  imports: [RouterLink, CurrencyPipe, DatePipe, TranslatePipe],
  template: `
    <div class="page-header">
      <div>
        <h1>{{ 'dashboard.welcome' | t }}</h1>
        <p class="muted" style="margin: 0.2rem 0 0;">{{ auth.user()?.name || auth.user()?.email }}</p>
      </div>
      <a routerLink="/orders" class="btn btn-primary">{{ 'dashboard.newOrder' | t }}</a>
    </div>

    <section class="summary-strip card" aria-label="Procurement status summary">
      <div class="summary-cell summary-highlight">
        <div class="muted">{{ 'dashboard.pendingApproval' | t }}</div>
        <div class="stat num">{{ pendingCount() }}</div>
      </div>
      <div class="summary-cell">
        <div class="muted">{{ 'dashboard.draftOrders' | t }}</div>
        <div class="stat num">{{ draftCount() }}</div>
      </div>
      <div class="summary-cell">
        <div class="muted">{{ 'dashboard.configuredStores' | t }}</div>
        <div class="stat num">{{ storeCount() }}</div>
      </div>
      <div class="summary-cell">
        <div class="muted">{{ 'dashboard.activeAi' | t }}</div>
        <div class="stat-sm">{{ activeProvider()?.name || 'Not configured' }}</div>
        @if (activeProvider()?.remainingCredits !== null && activeProvider()?.remainingCredits !== undefined) {
          <div class="muted num">
            {{ 'ai.credits' | t }}: {{ activeProvider()!.remainingCredits | currency:(activeProvider()!.creditsCurrency || 'USD') }}
          </div>
        }
      </div>
    </section>

    <section class="card" aria-labelledby="recent-orders-heading">
      <div class="between" style="margin-bottom: 0.75rem;">
        <h2 id="recent-orders-heading" style="margin: 0; font-size: 1.08rem;">{{ 'dashboard.recentOrders' | t }}</h2>
        <a routerLink="/orders">{{ 'orders.title' | t }}</a>
      </div>

      @if (recentOrders().length === 0) {
        <p class="muted">{{ 'common.empty' | t }} <a routerLink="/orders">{{ 'dashboard.newOrder' | t }}</a></p>
      } @else {
        <div class="table-wrap">
          <table>
            <thead>
              <tr>
                <th>Order</th>
                <th>{{ 'orders.orderTitle' | t }}</th>
                <th>{{ 'orders.country' | t }}</th>
                <th>Status</th>
                <th>{{ 'orders.total' | t }}</th>
                <th>Created</th>
              </tr>
            </thead>
            <tbody>
              @for (o of recentOrders(); track o.id) {
                <tr>
                  <td>
                    <a [routerLink]="['/orders', o.id]" translate="no" class="num"><strong>{{ o.orderNumber }}</strong></a>
                  </td>
                  <td>{{ o.title }}</td>
                  <td>{{ o.countryCode }}</td>
                  <td><span class="badge badge-brand">{{ o.status }}</span></td>
                  <td class="num">{{ o.totalAmount | currency:o.currencyCode }}</td>
                  <td class="muted num">{{ o.createdAt | date:'short' }}</td>
                </tr>
              }
            </tbody>
          </table>
        </div>
      }
    </section>
  `,
  styles: `
    .summary-strip {
      display: grid;
      grid-template-columns: repeat(auto-fit, minmax(180px, 1fr));
      gap: 0;
      padding: 0;
      overflow: hidden;
      margin-bottom: 1.25rem;
    }
    .summary-cell {
      padding: 1rem 1.15rem;
      border-right: 1px solid var(--border-subtle);
      border-bottom: 1px solid var(--border-subtle);
    }
    .summary-highlight {
      border-left: 4px solid var(--accent-cta);
    }
    .stat { font-family: var(--font-display); font-size: 1.9rem; font-weight: 700; margin-top: 0.25rem; }
    .stat-sm { font-family: var(--font-display); font-size: 1.1rem; font-weight: 700; margin-top: 0.35rem; }
  `,
})
export class DashboardComponent implements OnInit {
  readonly auth = inject(AuthService);
  private readonly ordersApi = inject(OrdersApiService);
  private readonly storesApi = inject(StoresApiService);
  private readonly aiApi = inject(AiProvidersApiService);

  readonly recentOrders = signal<OrderSummaryResponse[]>([]);
  readonly pendingCount = signal(0);
  readonly draftCount = signal(0);
  readonly storeCount = signal(0);
  readonly activeProvider = signal<AiProviderResponse | null>(null);

  ngOnInit(): void {
    this.ordersApi.list('', '', 1, 10).subscribe({
      next: (res) => this.recentOrders.set(res.items),
      error: () => void 0,
    });
    this.ordersApi.list('Submitted', '', 1, 1).subscribe({
      next: (res) => this.pendingCount.set(res.totalCount),
      error: () => void 0,
    });
    this.ordersApi.list('Draft', '', 1, 1).subscribe({
      next: (res) => this.draftCount.set(res.totalCount),
      error: () => void 0,
    });
    this.storesApi.listStores('', 1, 1).subscribe({
      next: (res) => this.storeCount.set(res.totalCount),
      error: () => void 0,
    });
    this.aiApi.list(1, 20).subscribe({
      next: (res) => this.activeProvider.set(res.items.find((p) => p.isActive) ?? null),
      error: () => void 0,
    });
  }
}
