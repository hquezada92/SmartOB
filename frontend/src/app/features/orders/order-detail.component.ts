import { CurrencyPipe, PercentPipe } from '@angular/common';
import { Component, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { OrderDetailResponse, OrderItemResponse, SecondaryMatchStrategy, StoreResponse } from '../../core/api/api.models';
import { OrdersApiService } from '../../core/api/orders-api.service';
import { StoresApiService } from '../../core/api/stores-api.service';
import { AuthService } from '../../core/auth/auth.service';
import { I18nService } from '../../core/i18n/i18n.service';
import { HasUnsavedChanges } from '../../shared/guards/unsaved-changes.guard';
import { TranslatePipe } from '../../shared/pipes/translate.pipe';
import { ConfirmDialogService } from '../../shared/ui/confirm-dialog.service';
import { SecurePhotoPreviewComponent } from '../../shared/ui/secure-photo-preview.component';
import { ToastService } from '../../shared/ui/toast.service';

@Component({
  selector: 'app-order-detail',
  standalone: true,
  imports: [FormsModule, RouterLink, CurrencyPipe, PercentPipe, TranslatePipe, SecurePhotoPreviewComponent],
  template: `
    <div style="margin-bottom: 0.75rem;">
      <a routerLink="/orders" class="muted">Back to {{ 'orders.title' | t }}</a>
    </div>

    @if (loading()) {
      <p class="muted">{{ 'common.loading' | t }}</p>
    } @else if (order(); as o) {
      <section class="card" style="margin-bottom: 1.15rem;">
        <div class="between">
          <div>
            <div class="row">
              <h1 style="margin: 0; font-size: 1.4rem;">
                <span translate="no" class="num">{{ o.orderNumber }}</span> — {{ o.title }}
              </h1>
              <span class="badge badge-brand" data-testid="order-status">{{ o.status }}</span>
            </div>
            <div class="row" style="margin-top: 0.45rem;">
              <span class="badge badge-neutral">{{ o.countryCode }}</span>
              <span class="muted">Secondary match: {{ o.secondaryMatchPreference }}</span>
              @if (o.autoPurchaseOnApproval) {
                <span class="badge badge-success">Auto-Purchase Enabled</span>
              }
            </div>
          </div>

          <div style="text-align: right;">
            <div class="muted">{{ 'orders.total' | t }}</div>
            <div class="num" style="font-family: var(--font-display); font-size: 1.65rem; font-weight: 700;" data-testid="order-total">
              {{ o.totalAmount | currency:o.currencyCode }}
            </div>
          </div>
        </div>

        @if (o.notes) {
          <p class="muted" style="margin: 0.65rem 0 0;">{{ o.notes }}</p>
        }
        @if (o.reviewNotes) {
          <div class="review-box">
            <strong>Review notes:</strong> {{ o.reviewNotes }}
          </div>
        }
      </section>

      @if (o.status === 'Draft') {
        <form class="card" style="margin-bottom: 1.15rem;" (ngSubmit)="addItem()">
          <h2 style="margin: 0 0 0.85rem; font-size: 1.08rem;">{{ 'orders.addItem' | t }}</h2>
          <div class="grid-3">
            <div class="field">
              <label for="itemName">{{ 'orders.itemName' | t }}</label>
              <input
                id="itemName"
                name="itemName"
                class="input"
                required
                autocomplete="off"
                [(ngModel)]="itemName"
                placeholder="1/2 PVC Ball Valve…"
              />
            </div>
            <div class="field">
              <label for="itemQty">{{ 'orders.quantity' | t }}</label>
              <input
                id="itemQty"
                name="itemQty"
                type="number"
                inputmode="numeric"
                min="1"
                class="input num"
                required
                [(ngModel)]="itemQuantity"
              />
            </div>
            <div class="field">
              <label for="itemStrategy">{{ 'orders.secondaryPref' | t }}</label>
              <select id="itemStrategy" name="itemStrategy" class="select" [(ngModel)]="itemStrategy">
                <option value="">Use Order Default ({{ o.secondaryMatchPreference }})</option>
                <option value="Cheapest">Cheapest</option>
                <option value="BestQuality">Best Quality</option>
                <option value="Both">Both</option>
              </select>
            </div>
          </div>
          <div class="grid-2">
            <div class="field">
              <label for="itemDesc">{{ 'orders.description' | t }}</label>
              <input
                id="itemDesc"
                name="itemDesc"
                class="input"
                autocomplete="off"
                [(ngModel)]="itemDescription"
                placeholder="Brand, gauge, dimensions…"
              />
            </div>
            <div class="field">
              <label for="itemStore">{{ 'orders.lookupStore' | t }}</label>
              <select id="itemStore" name="itemStore" class="select" [(ngModel)]="itemStoreConfigId">
                <option value="">{{ 'orders.allStoresPriority' | t }}</option>
                @for (st of countryStores(); track st.id) {
                  <option [value]="st.id">P{{ st.lookupPriority }} — {{ st.name }}</option>
                }
              </select>
            </div>
          </div>
          <button type="submit" class="btn btn-primary" [disabled]="busy()" data-testid="add-item-submit">
            {{ 'orders.addItem' | t }}
          </button>
        </form>
      }

      <div style="display: flex; flex-direction: column; gap: 1rem; margin-bottom: 1.25rem;">
        @for (item of o.items; track item.id) {
          <article class="card">
            <div class="between" style="align-items: flex-start;">
              <div class="row" style="align-items: flex-start;">
                @if (item.hasPhoto) {
                  <app-secure-photo-preview [orderId]="o.id" [itemId]="item.id" [version]="photoVersion()" [alt]="item.itemName" />
                }
                <div style="min-width: 0;">
                  <div class="row">
                    <strong style="font-size: 1.05rem;">{{ item.itemName }}</strong>
                    <span class="badge badge-neutral num">×{{ item.quantity }}</span>
                    @if (item.purchaseStatus !== 'NotRequested') {
                      <span class="badge" [class]="item.purchaseStatus === 'Succeeded' ? 'badge-success' : 'badge-warning'">
                        {{ item.purchaseStatus }}
                        @if (item.externalPurchaseReference) {
                          <span translate="no">({{ item.externalPurchaseReference }})</span>
                        }
                      </span>
                    }
                  </div>
                  @if (item.description) {
                    <div class="muted" style="margin-top: 0.25rem;">{{ item.description }}</div>
                  }
                  @if (item.lineTotal !== null) {
                    <div class="num" style="margin-top: 0.35rem; font-weight: 700;">
                      {{ item.unitPrice | currency:o.currencyCode }} × {{ item.quantity }} = {{ item.lineTotal | currency:o.currencyCode }}
                    </div>
                  }
                </div>
              </div>

              @if (o.status === 'Draft') {
                <div class="row">
                  <label class="btn btn-secondary btn-sm" style="cursor: pointer;">
                    {{ 'orders.capturePhoto' | t }}
                    <input
                      type="file"
                      accept="image/jpeg,image/png,image/webp"
                      capture="environment"
                      style="display: none;"
                      (change)="onPhotoSelected(item, $event)"
                    />
                  </label>
                  @if (countryStores().length > 0) {
                    <select
                      class="select lookup-store-select"
                      [attr.aria-label]="('orders.lookupStore' | t) + ' — ' + item.itemName"
                      [ngModel]="getLookupStoreId(item.id)"
                      (ngModelChange)="setLookupStoreId(item.id, $event)"
                      [name]="'lookup-store-' + item.id"
                      data-testid="item-lookup-store"
                    >
                      <option value="">{{ 'orders.allStoresPriority' | t }}</option>
                      @for (st of countryStores(); track st.id) {
                        <option [value]="st.id">P{{ st.lookupPriority }} — {{ st.name }}</option>
                      }
                    </select>
                  }
                  <button
                    type="button"
                    class="btn btn-brand btn-sm num"
                    [disabled]="lookingUpItemId() === item.id || cooldownRemainingSeconds(item) > 0"
                    (click)="runLookup(item)"
                    data-testid="ai-lookup-btn"
                  >
                    @if (lookingUpItemId() === item.id) {
                      {{ 'orders.lookingUp' | t }}
                    } @else if (cooldownRemainingSeconds(item) > 0) {
                      {{ 'orders.waitCooldown' | t }} {{ cooldownRemainingSeconds(item) }}s…
                    } @else {
                      {{ 'orders.aiLookup' | t }}
                    }
                  </button>
                  <button
                    type="button"
                    class="btn btn-secondary btn-sm"
                    (click)="toggleManualQuote(item)"
                    data-testid="manual-quote-btn"
                  >
                    {{ 'orders.addManualQuote' | t }}
                  </button>
                  <button
                    type="button"
                    class="btn btn-danger btn-sm"
                    [attr.aria-label]="'Remove ' + item.itemName"
                    (click)="removeItem(item)"
                  >
                    {{ 'common.delete' | t }}
                  </button>
                </div>
              }
            </div>

            @if (o.status === 'Draft' && manualQuoteItemId() === item.id) {
              <form class="manual-quote-panel" (ngSubmit)="saveManualQuote(item)">
                <div class="between" style="margin-bottom: 0.65rem;">
                  <strong style="font-size: 0.95rem;">{{ 'orders.manualQuoteTitle' | t }}</strong>
                  <button type="button" class="btn btn-secondary btn-sm" (click)="closeManualQuote()">
                    {{ 'common.cancel' | t }}
                  </button>
                </div>

                @if (countryStores().length > 0) {
                  <div class="row" style="margin-bottom: 0.75rem; flex-wrap: wrap;">
                    <span class="muted" style="font-size: 0.82rem;">{{ 'orders.quickSearchStores' | t }}</span>
                    @for (st of countryStores(); track st.id) {
                      <a
                        [href]="buildStoreSearchUrl(st.baseUrl, item.itemName)"
                        target="_blank"
                        rel="noopener noreferrer"
                        class="btn btn-secondary btn-sm"
                      >
                        P{{ st.lookupPriority }} {{ st.name }} ↗
                      </a>
                    }
                  </div>
                }

                <div class="grid-3">
                  <div class="field">
                    <label [attr.for]="'mq-store-' + item.id">Store</label>
                    <select
                      [id]="'mq-store-' + item.id"
                      name="manualStoreConfigId"
                      class="select"
                      required
                      [(ngModel)]="manualStoreConfigId"
                    >
                      @for (st of countryStores(); track st.id) {
                        <option [value]="st.id">P{{ st.lookupPriority }} — {{ st.name }}</option>
                      }
                    </select>
                  </div>
                  <div class="field">
                    <label [attr.for]="'mq-price-' + item.id">Unit Price ({{ o.currencyCode }})</label>
                    <input
                      [id]="'mq-price-' + item.id"
                      name="manualPrice"
                      type="number"
                      inputmode="decimal"
                      step="0.01"
                      min="0.01"
                      class="input num"
                      required
                      [(ngModel)]="manualPrice"
                      placeholder="12.95"
                    />
                  </div>
                  <div class="field">
                    <label [attr.for]="'mq-sku-' + item.id">SKU / Code</label>
                    <input
                      [id]="'mq-sku-' + item.id"
                      name="manualSku"
                      class="input"
                      autocomplete="off"
                      [(ngModel)]="manualSku"
                      placeholder="629006"
                    />
                  </div>
                </div>

                <div class="grid-2">
                  <div class="field">
                    <label [attr.for]="'mq-url-' + item.id">Product Page URL</label>
                    <input
                      [id]="'mq-url-' + item.id"
                      name="manualUrl"
                      type="url"
                      class="input"
                      required
                      autocomplete="off"
                      [(ngModel)]="manualUrl"
                      (ngModelChange)="onManualUrlChanged($event)"
                      placeholder="https://www.freundferreteria.com/producto/..."
                    />
                  </div>
                  <div class="field">
                    <label [attr.for]="'mq-title-' + item.id">Product Title</label>
                    <input
                      [id]="'mq-title-' + item.id"
                      name="manualTitle"
                      class="input"
                      required
                      autocomplete="off"
                      [(ngModel)]="manualTitle"
                    />
                  </div>
                </div>

                <div class="field">
                  <label [attr.for]="'mq-notes-' + item.id">Notes (optional)</label>
                  <input
                    [id]="'mq-notes-' + item.id"
                    name="manualNotes"
                    class="input"
                    autocomplete="off"
                    [(ngModel)]="manualNotes"
                    placeholder="Verified price on store site…"
                  />
                </div>

                <button
                  type="submit"
                  class="btn btn-primary btn-sm"
                  [disabled]="busy() || !manualStoreConfigId || !manualUrl.trim() || !manualTitle.trim() || !manualPrice"
                  data-testid="save-manual-quote-btn"
                >
                  {{ 'orders.saveManualQuote' | t }}
                </button>
              </form>
            }

            @if (item.matches.length > 0) {
              <div class="grid-3" style="margin-top: 0.9rem;">
                @for (m of item.matches; track m.id) {
                  <div class="match-card" [class.match-selected]="m.isSelected">
                    <div class="between">
                      <span class="badge" [class]="categoryBadge(m.matchCategory)">{{ m.matchCategory }}</span>
                      <span class="muted num">P{{ m.storePriority }} {{ m.storeName }}</span>
                    </div>
                    <div style="font-weight: 700; margin: 0.45rem 0 0.2rem;">{{ m.productTitle }}</div>
                    <div class="between" style="margin-bottom: 0.35rem;">
                      <span class="muted" translate="no">SKU {{ m.productSku }}</span>
                      <strong class="num" style="font-size: 1.1rem;">{{ m.price | currency:m.currencyCode }}</strong>
                    </div>
                    <div class="muted" style="font-size: 0.8rem; margin-bottom: 0.65rem;">
                      {{ m.aiReasoning }} (<span class="num">{{ m.confidenceScore | percent:'1.0-0' }}</span>)
                    </div>
                    <div class="between">
                      <a
                        [href]="m.productUrl"
                        target="_blank"
                        rel="noopener noreferrer"
                        class="btn btn-secondary btn-sm"
                        data-testid="store-direct-link"
                      >
                        {{ 'orders.openStoreLink' | t }}
                      </a>
                      @if (canSelectMatch()) {
                        <button
                          type="button"
                          class="btn btn-sm"
                          [class]="m.isSelected ? 'btn-success' : 'btn-primary'"
                          [disabled]="m.isSelected || busy()"
                          (click)="selectMatch(item.id, m.id)"
                        >
                          {{ m.isSelected ? ('orders.selected' | t) : ('orders.selectOption' | t) }}
                        </button>
                      }
                    </div>
                  </div>
                }
              </div>
            }
          </article>
        }
      </div>

      <section class="card" aria-label="Order workflow actions">
        @if (o.status === 'Draft') {
          <div class="between">
            <span class="muted">Review your items and matched prices, then send the order for approval.</span>
            <button
              type="button"
              class="btn btn-primary"
              [disabled]="o.items.length === 0 || busy()"
              (click)="submitOrder()"
              data-testid="submit-order-btn"
            >
              {{ 'orders.submitForApproval' | t }}
            </button>
          </div>
        }

        @if (o.status === 'Submitted' && isApprover()) {
          <div class="field">
            <label for="reviewNotes">{{ 'orders.reviewNotes' | t }}</label>
            <textarea id="reviewNotes" class="textarea" [(ngModel)]="reviewNotes" placeholder="Approved for site delivery…"></textarea>
          </div>
          <div class="row">
            <button type="button" class="btn btn-success" [disabled]="busy()" (click)="approve(false)" data-testid="approve-btn">
              {{ 'orders.approve' | t }}
            </button>
            <button type="button" class="btn btn-primary" [disabled]="busy()" (click)="approve(true)" data-testid="approve-buy-btn">
              {{ 'orders.approveAndBuy' | t }}
            </button>
            <button type="button" class="btn btn-danger" [disabled]="busy()" (click)="reject()" data-testid="reject-btn">
              {{ 'orders.reject' | t }}
            </button>
          </div>
        }

        @if ((o.status === 'Approved' || o.status === 'PartiallyPurchased' || o.status === 'PurchaseFailed') && isApprover()) {
          <div class="between">
            <span class="muted">Run automated checkout on stores configured with checkout credentials.</span>
            <button type="button" class="btn btn-primary" [disabled]="busy()" (click)="retryPurchase()">
              {{ 'orders.retryPurchase' | t }}
            </button>
          </div>
        }
      </section>
    }
  `,
  styles: `
    .review-box {
      margin-top: 0.75rem;
      padding: 0.65rem 0.85rem;
      border-radius: var(--radius-sm);
      background: var(--bg-subtle);
      font-size: 0.9rem;
    }
    .match-card {
      border: 1px solid var(--border-subtle);
      border-radius: var(--radius-sm);
      padding: 0.85rem;
      background: var(--bg-page);
      display: flex;
      flex-direction: column;
      justify-content: space-between;
    }
    .match-selected {
      border: 2px solid var(--brand);
      background: var(--brand-soft);
    }
    .manual-quote-panel {
      margin-top: 0.9rem;
      padding: 0.9rem;
      border: 1px dashed var(--border-strong);
      border-radius: var(--radius-sm);
      background: var(--bg-subtle);
    }
    .lookup-store-select {
      width: auto;
      min-width: 170px;
      max-width: 220px;
      padding: 0.35rem 0.6rem;
      font-size: 0.82rem;
      min-height: 32px;
    }
  `,
})
export class OrderDetailComponent implements OnInit, OnDestroy, HasUnsavedChanges {
  private readonly route = inject(ActivatedRoute);
  private readonly ordersApi = inject(OrdersApiService);
  private readonly storesApi = inject(StoresApiService);
  private readonly auth = inject(AuthService);
  private readonly toast = inject(ToastService);
  private readonly confirmDialog = inject(ConfirmDialogService);
  private readonly i18n = inject(I18nService);

  readonly order = signal<OrderDetailResponse | null>(null);
  readonly countryStores = signal<StoreResponse[]>([]);
  readonly loading = signal(true);
  readonly busy = signal(false);
  readonly lookingUpItemId = signal<string | null>(null);
  readonly manualQuoteItemId = signal<string | null>(null);
  readonly lookupStoreByItem = signal<Record<string, string>>({});
  readonly photoVersion = signal(0);
  readonly nowMs = signal(Date.now());
  private cooldownTimer: ReturnType<typeof setInterval> | null = null;

  itemName = '';
  itemDescription = '';
  itemQuantity = 1;
  itemStrategy: SecondaryMatchStrategy | '' = '';
  itemStoreConfigId = '';
  reviewNotes = '';

  manualStoreConfigId = '';
  manualTitle = '';
  manualSku = '';
  manualUrl = '';
  manualPrice: number | null = null;
  manualNotes = '';

  readonly isApprover = computed(() => this.auth.hasRole('AppAdmin', 'TenantAdmin', 'Approver'));
  readonly canSelectMatch = computed(() => {
    const status = this.order()?.status;
    return status === 'Draft' || (status === 'Submitted' && this.isApprover());
  });

  hasUnsavedChanges(): boolean {
    return this.itemName.trim().length > 0 || this.itemDescription.trim().length > 0;
  }

  ngOnInit(): void {
    this.cooldownTimer = setInterval(() => this.nowMs.set(Date.now()), 1000);
    const id = this.route.snapshot.paramMap.get('id');
    if (id) {
      this.reload(id);
    }
  }

  ngOnDestroy(): void {
    if (this.cooldownTimer) {
      clearInterval(this.cooldownTimer);
      this.cooldownTimer = null;
    }
  }

  cooldownRemainingSeconds(item: OrderItemResponse): number {
    if (!item.nextLookupAllowedAt) {
      return 0;
    }
    const diffMs = Date.parse(item.nextLookupAllowedAt) - this.nowMs();
    return diffMs > 0 ? Math.ceil(diffMs / 1000) : 0;
  }

  reload(id?: string): void {
    const orderId = id ?? this.order()?.id;
    if (!orderId) {
      return;
    }
    this.ordersApi.get(orderId).subscribe({
      next: (o) => {
        this.order.set(o);
        this.loading.set(false);
        this.loadCountryStores(o.countryCode);
      },
      error: () => {
        this.loading.set(false);
        this.toast.show('Could not load order. Refresh to try again.', 'error');
      },
    });
  }

  private loadCountryStores(countryCode: string): void {
    this.storesApi.listStores(countryCode, 1, 50).subscribe({
      next: (res) => {
        const enabled = res.items
          .filter((s) => s.isEnabled)
          .sort((a, b) => a.lookupPriority - b.lookupPriority);
        this.countryStores.set(enabled);
      },
      error: () => {
        // Non-blocking: manual quote dropdown simply stays empty if user lacks store read access.
      },
    });
  }

  toggleManualQuote(item: OrderItemResponse): void {
    if (this.manualQuoteItemId() === item.id) {
      this.closeManualQuote();
      return;
    }
    this.manualQuoteItemId.set(item.id);
    this.manualStoreConfigId = this.countryStores()[0]?.id ?? '';
    this.manualTitle = item.itemName;
    this.manualSku = '';
    this.manualUrl = '';
    this.manualPrice = null;
    this.manualNotes = '';
  }

  closeManualQuote(): void {
    this.manualQuoteItemId.set(null);
  }

  onManualUrlChanged(url: string): void {
    const trimmed = url.trim();
    if (!trimmed) {
      return;
    }
    try {
      const parsed = new URL(trimmed);
      const host = parsed.hostname.toLowerCase().replace(/^www\./, '');
      const matchedStore = this.countryStores().find((s) => {
        try {
          const storeHost = new URL(s.baseUrl).hostname.toLowerCase().replace(/^www\./, '');
          return host === storeHost || host.endsWith('.' + storeHost);
        } catch {
          return false;
        }
      });
      if (matchedStore) {
        this.manualStoreConfigId = matchedStore.id;
      }

      if (!this.manualSku.trim()) {
        const idMatch = parsed.pathname.match(/\/(\d{4,10})(?:\/|$|\.)/);
        if (idMatch?.[1]) {
          this.manualSku = idMatch[1];
        }
      }
    } catch {
      // Incomplete URL while user is typing.
    }
  }

  saveManualQuote(item: OrderItemResponse): void {
    const o = this.order();
    if (!o || !this.manualStoreConfigId || !this.manualUrl.trim() || !this.manualTitle.trim() || !this.manualPrice) {
      return;
    }
    this.busy.set(true);
    this.ordersApi
      .addManualMatch(o.id, item.id, {
        storeConfigId: this.manualStoreConfigId,
        productTitle: this.manualTitle.trim(),
        productSku: this.manualSku.trim() || null,
        productUrl: this.manualUrl.trim(),
        price: Number(this.manualPrice),
        currencyCode: o.currencyCode,
        notes: this.manualNotes.trim() || null,
        selectImmediately: true,
      })
      .subscribe({
        next: (updated) => {
          this.order.set(updated);
          this.busy.set(false);
          this.closeManualQuote();
          this.toast.show('Manual store quote added and selected.', 'success');
        },
        error: (err: { error?: { detail?: string } }) => {
          this.busy.set(false);
          this.toast.show(err?.error?.detail || 'Could not save store link. Check URL and price.', 'error');
        },
      });
  }

  buildStoreSearchUrl(baseUrl: string, query: string): string {
    const trimmed = baseUrl.replace(/\/+$/, '');
    const encoded = encodeURIComponent(query.trim());
    const lower = trimmed.toLowerCase();
    if (lower.includes('freundferreteria.com')) {
      return `${trimmed}/Productos?buscar=${encoded}`;
    }
    if (lower.includes('vidri.com.sv') || lower.includes('ferreteriavidri.com')) {
      return `${trimmed}/busqueda?q=${encoded}`;
    }
    if (lower.includes('epaenlinea.com')) {
      return `${trimmed}/catalogsearch/result/?q=${encoded}`;
    }
    if (lower.includes('homedepot.com')) {
      return `${trimmed}/s/${encoded}`;
    }
    return `${trimmed}/?s=${encoded}`;
  }

  getLookupStoreId(itemId: string): string {
    return this.lookupStoreByItem()[itemId] ?? '';
  }

  setLookupStoreId(itemId: string, storeId: string): void {
    this.lookupStoreByItem.update((map) => ({ ...map, [itemId]: storeId || '' }));
  }

  addItem(): void {
    const o = this.order();
    if (!o || !this.itemName.trim()) {
      return;
    }
    const chosenStoreId = this.itemStoreConfigId;
    this.busy.set(true);
    this.ordersApi
      .addItem(o.id, {
        itemName: this.itemName.trim(),
        description: this.itemDescription.trim() || null,
        quantity: Number(this.itemQuantity) || 1,
        secondaryMatchOverride: this.itemStrategy || null,
      })
      .subscribe({
        next: (created) => {
          if (chosenStoreId && created?.id) {
            this.setLookupStoreId(created.id, chosenStoreId);
          }
          this.itemName = '';
          this.itemDescription = '';
          this.itemQuantity = 1;
          this.itemStrategy = '';
          this.itemStoreConfigId = '';
          this.busy.set(false);
          this.toast.show('Item added.', 'success');
          this.reload(o.id);
        },
        error: () => {
          this.busy.set(false);
          this.toast.show('Could not add item. Check item name and quantity.', 'error');
        },
      });
  }

  async removeItem(item: OrderItemResponse): Promise<void> {
    const o = this.order();
    if (!o) {
      return;
    }
    const accepted = await this.confirmDialog.confirm({
      title: this.i18n.translate('confirm.removeItemTitle'),
      message: this.i18n.translate('confirm.removeItemMessage').replace('{name}', item.itemName),
      confirmLabel: this.i18n.translate('common.delete'),
      cancelLabel: this.i18n.translate('common.cancel'),
      tone: 'danger',
    });
    if (!accepted) {
      return;
    }
    this.ordersApi.removeItem(o.id, item.id).subscribe({
      next: () => {
        this.toast.show('Item removed.', 'info');
        this.reload(o.id);
      },
      error: () => this.toast.show('Could not remove item. Try again.', 'error'),
    });
  }

  onPhotoSelected(item: OrderItemResponse, event: Event): void {
    const o = this.order();
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0];
    if (!o || !file) {
      return;
    }
    this.busy.set(true);
    this.ordersApi.uploadPhoto(o.id, item.id, file).subscribe({
      next: () => {
        this.busy.set(false);
        this.photoVersion.update((v) => v + 1);
        this.toast.show('Photo encrypted and uploaded.', 'success');
        this.reload(o.id);
      },
      error: () => {
        this.busy.set(false);
        this.toast.show('Photo rejected. Upload a valid JPEG, PNG, or WebP image under 10 MB.', 'error');
      },
    });
  }

  runLookup(item: OrderItemResponse): void {
    const o = this.order();
    if (!o || this.cooldownRemainingSeconds(item) > 0) {
      return;
    }
    const chosenStoreId = this.getLookupStoreId(item.id) || null;
    this.lookingUpItemId.set(item.id);
    this.ordersApi.runLookup(o.id, item.id, item.secondaryMatchOverride, chosenStoreId).subscribe({
      next: () => {
        this.lookingUpItemId.set(null);
        this.nowMs.set(Date.now());
        this.toast.show('Store prices updated.', 'success');
        this.reload(o.id);
      },
      error: (err: { error?: { detail?: string } }) => {
        this.lookingUpItemId.set(null);
        this.nowMs.set(Date.now());
        const detail = err?.error?.detail || 'Price lookup failed. Verify an active AI API and enabled stores exist.';
        this.toast.show(detail, 'error');
        this.reload(o.id);
      },
    });
  }

  selectMatch(itemId: string, matchId: string): void {
    const o = this.order();
    if (!o) {
      return;
    }
    this.busy.set(true);
    this.ordersApi.selectMatch(o.id, itemId, matchId).subscribe({
      next: (updated) => {
        this.order.set(updated);
        this.busy.set(false);
        this.toast.show('Selected store option updated.', 'success');
      },
      error: () => {
        this.busy.set(false);
        this.toast.show('Could not update store option.', 'error');
      },
    });
  }

  submitOrder(): void {
    const o = this.order();
    if (!o) {
      return;
    }
    this.busy.set(true);
    this.ordersApi.submit(o.id).subscribe({
      next: (updated) => {
        this.order.set(updated);
        this.busy.set(false);
        this.toast.show('Order sent for approval.', 'success');
      },
      error: () => {
        this.busy.set(false);
        this.toast.show('Could not send order. Ensure at least one item is added.', 'error');
      },
    });
  }

  approve(autoPurchase: boolean): void {
    const o = this.order();
    if (!o) {
      return;
    }
    this.busy.set(true);
    this.ordersApi.approve(o.id, this.reviewNotes.trim() || null, autoPurchase).subscribe({
      next: (updated) => {
        this.order.set(updated);
        this.busy.set(false);
        this.toast.show(`Order status: ${updated.status}`, 'success');
      },
      error: () => {
        this.busy.set(false);
        this.toast.show('Approval failed. Ensure every item has a selected store match.', 'error');
      },
    });
  }

  reject(): void {
    const o = this.order();
    if (!o || !this.reviewNotes.trim()) {
      this.toast.show('Add rejection notes before rejecting an order.', 'error');
      return;
    }
    this.busy.set(true);
    this.ordersApi.reject(o.id, this.reviewNotes.trim()).subscribe({
      next: (updated) => {
        this.order.set(updated);
        this.busy.set(false);
        this.toast.show('Order rejected.', 'info');
      },
      error: () => {
        this.busy.set(false);
        this.toast.show('Could not reject order.', 'error');
      },
    });
  }

  retryPurchase(): void {
    const o = this.order();
    if (!o) {
      return;
    }
    this.busy.set(true);
    this.ordersApi.triggerPurchase(o.id).subscribe({
      next: (updated) => {
        this.order.set(updated);
        this.busy.set(false);
        this.toast.show(`Purchase status: ${updated.status}`, 'success');
      },
      error: () => {
        this.busy.set(false);
        this.toast.show('Auto-purchase failed. Check store credentials and retry.', 'error');
      },
    });
  }

  categoryBadge(category: string): string {
    if (category === 'ManualQuote') return 'badge badge-success';
    if (category === 'PrimaryPriority') return 'badge badge-brand';
    if (category === 'Cheapest') return 'badge badge-success';
    return 'badge badge-warning';
  }
}
