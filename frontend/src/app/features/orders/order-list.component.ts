import { CurrencyPipe, DatePipe } from '@angular/common';
import { Component, OnInit, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import {
  CountryResponse,
  OrderStatus,
  OrderSummaryResponse,
  SecondaryMatchStrategy,
} from '../../core/api/api.models';
import { OrdersApiService } from '../../core/api/orders-api.service';
import { StoresApiService } from '../../core/api/stores-api.service';
import { TranslatePipe } from '../../shared/pipes/translate.pipe';
import { ToastService } from '../../shared/ui/toast.service';

@Component({
  selector: 'app-order-list',
  standalone: true,
  imports: [FormsModule, RouterLink, CurrencyPipe, DatePipe, TranslatePipe],
  template: `
    <div class="page-header">
      <h1>{{ 'orders.title' | t }}</h1>
      <button type="button" class="btn btn-primary" (click)="showCreate.set(!showCreate())" data-testid="new-order-btn">
        {{ 'orders.create' | t }}
      </button>
    </div>

    @if (showCreate()) {
      <form class="card" style="margin-bottom: 1.25rem;" (ngSubmit)="createOrder()">
        <h2 style="margin: 0 0 0.85rem; font-size: 1.08rem;">{{ 'orders.create' | t }}</h2>
        <div class="grid-2">
          <div class="field">
            <label for="orderTitle">{{ 'orders.orderTitle' | t }}</label>
            <input
              id="orderTitle"
              name="title"
              class="input"
              required
              autocomplete="off"
              [(ngModel)]="newTitle"
              placeholder="Site #4 Plumbing Parts…"
            />
          </div>
          <div class="field">
            <label for="orderCountry">{{ 'orders.country' | t }}</label>
            <select id="orderCountry" name="countryCode" class="select" [(ngModel)]="newCountryCode">
              @for (c of countries(); track c.code) {
                <option [value]="c.code">{{ c.name }} ({{ c.code }})</option>
              }
            </select>
          </div>
          <div class="field">
            <label for="secondaryPref">{{ 'orders.secondaryPref' | t }}</label>
            <select id="secondaryPref" name="secondaryPref" class="select" [(ngModel)]="newSecondary">
              <option value="Cheapest">Cheapest</option>
              <option value="BestQuality">Best Quality</option>
              <option value="Both">Both (Cheapest &amp; Best Quality)</option>
            </select>
          </div>
          <div class="field" style="justify-content: flex-end;">
            <label for="autoPurchase" class="row" style="cursor: pointer; min-height: 44px;">
              <input id="autoPurchase" type="checkbox" name="autoPurchase" [(ngModel)]="newAutoPurchase" />
              <span>{{ 'orders.autoPurchase' | t }}</span>
            </label>
          </div>
        </div>
        <div class="field">
          <label for="orderNotes">{{ 'orders.notes' | t }}</label>
          <textarea id="orderNotes" name="notes" class="textarea" [(ngModel)]="newNotes" placeholder="Delivery site or urgency…"></textarea>
        </div>
        <div class="row">
          <button type="submit" class="btn btn-primary" [disabled]="creating()" data-testid="create-order-submit">
            {{ 'orders.create' | t }}
          </button>
          <button type="button" class="btn btn-secondary" (click)="showCreate.set(false)">
            {{ 'common.cancel' | t }}
          </button>
        </div>
      </form>
    }

    <div class="card" style="margin-bottom: 1rem;">
      <div class="row">
        <div class="field" style="margin-bottom: 0; min-width: 190px;">
          <label for="statusFilter">Status</label>
          <select
            id="statusFilter"
            class="select"
            [ngModel]="statusFilter()"
            (ngModelChange)="onFilterChange($event, countryFilter())"
          >
            <option value="">All Statuses</option>
            <option value="Draft">Draft</option>
            <option value="Submitted">Submitted (Needs Approval)</option>
            <option value="Approved">Approved</option>
            <option value="PurchaseSubmitted">PurchaseSubmitted</option>
            <option value="Rejected">Rejected</option>
          </select>
        </div>

        <div class="field" style="margin-bottom: 0; min-width: 190px;">
          <label for="countryFilter">{{ 'orders.country' | t }}</label>
          <select
            id="countryFilter"
            class="select"
            [ngModel]="countryFilter()"
            (ngModelChange)="onFilterChange(statusFilter(), $event)"
          >
            <option value="">All Countries</option>
            @for (c of countries(); track c.code) {
              <option [value]="c.code">{{ c.name }} ({{ c.code }})</option>
            }
          </select>
        </div>
      </div>
    </div>

    @if (loading()) {
      <p class="muted">{{ 'common.loading' | t }}</p>
    } @else if (orders().length === 0) {
      <div class="card">
        <p class="muted" style="margin: 0;">{{ 'common.empty' | t }} Create your first order above to start comparing store prices.</p>
      </div>
    } @else {
      <div class="grid-2">
        @for (o of orders(); track o.id) {
          <a [routerLink]="['/orders', o.id]" class="card order-card">
            <div class="between">
              <strong translate="no" class="num">{{ o.orderNumber }}</strong>
              <span class="badge" [class]="statusBadge(o.status)">{{ o.status }}</span>
            </div>
            <div style="font-weight: 700; margin: 0.45rem 0 0.35rem;">{{ o.title }}</div>
            <div class="between">
              <div class="row">
                <span class="badge badge-neutral">{{ o.countryCode }}</span>
                <span class="muted num">{{ o.itemCount }} items</span>
                <span class="muted">{{ o.secondaryMatchPreference }}</span>
              </div>
              <strong class="num" style="color: var(--text-primary);">{{ o.totalAmount | currency:o.currencyCode }}</strong>
            </div>
            <div class="muted num" style="margin-top: 0.4rem; font-size: 0.78rem;">{{ o.createdAt | date:'medium' }}</div>
          </a>
        }
      </div>
    }
  `,
  styles: `
    .order-card {
      display: block;
      color: var(--text-primary);
      transition: border-color 0.14s ease;
    }
    .order-card:hover {
      border-color: var(--brand);
      text-decoration: none;
    }
  `,
})
export class OrderListComponent implements OnInit {
  private readonly ordersApi = inject(OrdersApiService);
  private readonly storesApi = inject(StoresApiService);
  private readonly toast = inject(ToastService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);

  readonly orders = signal<OrderSummaryResponse[]>([]);
  readonly countries = signal<CountryResponse[]>([]);
  readonly statusFilter = signal<OrderStatus | ''>('');
  readonly countryFilter = signal('');
  readonly loading = signal(false);
  readonly showCreate = signal(false);
  readonly creating = signal(false);

  newTitle = '';
  newCountryCode = 'SV';
  newSecondary: SecondaryMatchStrategy = 'Both';
  newAutoPurchase = false;
  newNotes = '';

  ngOnInit(): void {
    const qp = this.route.snapshot.queryParamMap;
    this.statusFilter.set((qp.get('status') as OrderStatus) || '');
    this.countryFilter.set(qp.get('country') || '');

    this.storesApi.listCountries().subscribe({
      next: (list) => {
        this.countries.set(list);
        if (list.length > 0 && !list.some((c) => c.code === this.newCountryCode)) {
          this.newCountryCode = list[0].code;
        }
      },
    });
    this.load();
  }

  onFilterChange(status: OrderStatus | '', country: string): void {
    this.statusFilter.set(status);
    this.countryFilter.set(country);
    void this.router.navigate([], {
      relativeTo: this.route,
      queryParams: { status: status || null, country: country || null },
      queryParamsHandling: 'merge',
    });
    this.load();
  }

  load(): void {
    this.loading.set(true);
    this.ordersApi.list(this.statusFilter(), this.countryFilter(), 1, 30).subscribe({
      next: (res) => {
        this.orders.set(res.items);
        this.loading.set(false);
      },
      error: () => {
        this.loading.set(false);
        this.toast.show('Could not load orders. Refresh the page to try again.', 'error');
      },
    });
  }

  createOrder(): void {
    if (!this.newTitle.trim()) {
      return;
    }
    this.creating.set(true);
    this.ordersApi
      .create({
        title: this.newTitle.trim(),
        countryCode: this.newCountryCode,
        notes: this.newNotes.trim() || null,
        secondaryMatchPreference: this.newSecondary,
        autoPurchaseOnApproval: this.newAutoPurchase,
      })
      .subscribe({
        next: (created) => {
          this.creating.set(false);
          this.toast.show(`Order ${created.orderNumber} created.`, 'success');
          void this.router.navigate(['/orders', created.id]);
        },
        error: () => {
          this.creating.set(false);
          this.toast.show('Could not create order. Check the title and country, then try again.', 'error');
        },
      });
  }

  statusBadge(status: OrderStatus): string {
    switch (status) {
      case 'Approved':
      case 'PurchaseSubmitted':
      case 'Completed':
        return 'badge badge-success';
      case 'Submitted':
      case 'PartiallyPurchased':
        return 'badge badge-warning';
      case 'Rejected':
      case 'PurchaseFailed':
        return 'badge badge-danger';
      default:
        return 'badge badge-neutral';
    }
  }
}
