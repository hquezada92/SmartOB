import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { CountryResponse, StoreResponse } from '../../core/api/api.models';
import { StoresApiService } from '../../core/api/stores-api.service';
import { AuthService } from '../../core/auth/auth.service';
import { I18nService } from '../../core/i18n/i18n.service';
import { TranslatePipe } from '../../shared/pipes/translate.pipe';
import { ConfirmDialogService } from '../../shared/ui/confirm-dialog.service';
import { ToastService } from '../../shared/ui/toast.service';

@Component({
  selector: 'app-stores',
  standalone: true,
  imports: [FormsModule, TranslatePipe],
  template: `
    <div class="page-header">
      <h1>{{ 'stores.title' | t }}</h1>
      <div class="row">
        @if (canManage() && priorityDirty()) {
          <button type="button" class="btn btn-success" (click)="savePriorities()" data-testid="save-priorities-btn">
            {{ 'stores.savePriorities' | t }}
          </button>
        }
        @if (canManage()) {
          <button type="button" class="btn btn-primary" (click)="showAdd.set(!showAdd())" data-testid="add-store-btn">
            {{ 'stores.add' | t }}
          </button>
        }
      </div>
    </div>

    @if (isPlatformAdminWithoutTenant()) {
      <div class="card" style="margin-bottom: 1rem; border-left: 4px solid var(--warning);">
        <strong>Platform Admin view:</strong> Sign in as a <code>TenantAdmin</code> (for example, <code translate="no">admin&#64;demo.smartob.local</code>) to add or edit organization stores.
      </div>
    }

    @if (showAdd() && canManage()) {
      <form class="card" style="margin-bottom: 1.15rem;" (ngSubmit)="createStore()">
        <h2 style="margin: 0 0 0.85rem; font-size: 1.08rem;">{{ 'stores.add' | t }}</h2>
        <div class="grid-2">
          <div class="field">
            <label for="storeName">{{ 'stores.name' | t }}</label>
            <input id="storeName" class="input" name="name" required autocomplete="off" [(ngModel)]="name" placeholder="Freund, Vidrí, EPA…" />
          </div>
          <div class="field">
            <label for="storeUrl">{{ 'stores.url' | t }}</label>
            <input
              id="storeUrl"
              class="input"
              name="baseUrl"
              type="url"
              required
              spellcheck="false"
              autocomplete="off"
              [(ngModel)]="baseUrl"
              placeholder="https://www.freundferreteria.com…"
            />
          </div>
          <div class="field">
            <label for="storeCountry">{{ 'orders.country' | t }}</label>
            <select id="storeCountry" class="select" name="countryCode" [(ngModel)]="countryCode">
              @for (c of countries(); track c.code) {
                <option [value]="c.code">{{ c.name }} ({{ c.code }})</option>
              }
            </select>
          </div>
          <div class="field">
            <label for="storePriority">{{ 'stores.priority' | t }}</label>
            <input id="storePriority" class="input num" name="priority" type="number" inputmode="numeric" min="1" [(ngModel)]="lookupPriority" />
          </div>
          <div class="field">
            <label for="storeUsername">{{ 'stores.credentials' | t }} — Username</label>
            <input id="storeUsername" class="input" name="accountUsername" spellcheck="false" [(ngModel)]="accountUsername" autocomplete="off" />
          </div>
          <div class="field">
            <label for="storeSecret">{{ 'stores.credentials' | t }} — Password / API Secret</label>
            <input id="storeSecret" class="input" name="accountSecret" type="password" [(ngModel)]="accountSecret" autocomplete="new-password" />
          </div>
        </div>
        <div class="field">
          <label for="storeAutoPurchase" class="row" style="cursor: pointer; min-height: 44px;">
            <input id="storeAutoPurchase" type="checkbox" name="autoPurchase" [(ngModel)]="autoPurchaseEnabled" />
            <span>{{ 'stores.autoPurchase' | t }}</span>
          </label>
        </div>
        <div class="row">
          <button type="submit" class="btn btn-primary" [disabled]="saving()">{{ 'stores.add' | t }}</button>
          <button type="button" class="btn btn-secondary" (click)="showAdd.set(false)">{{ 'common.cancel' | t }}</button>
        </div>
      </form>
    }

    <div class="card" style="margin-bottom: 1rem;">
      <div class="field" style="margin-bottom: 0; max-width: 240px;">
        <label for="storeCountryFilter">{{ 'orders.country' | t }}</label>
        <select
          id="storeCountryFilter"
          class="select"
          [ngModel]="selectedCountry()"
          (ngModelChange)="selectedCountry.set($event); load()"
        >
          <option value="">All Countries</option>
          @for (c of countries(); track c.code) {
            <option [value]="c.code">{{ c.name }} ({{ c.code }})</option>
          }
        </select>
      </div>
    </div>

    <div style="display: flex; flex-direction: column; gap: 0.75rem;">
      @for (s of stores(); track s.id; let idx = $index) {
        <div class="card between">
          <div style="min-width: 0;">
            <div class="row">
              <span class="badge badge-brand num">#{{ s.lookupPriority }}</span>
              <strong>{{ s.name }}</strong>
              <span class="badge badge-neutral">{{ s.countryCode }}</span>
              @if (s.autoPurchaseEnabled) {
                <span class="badge badge-success">Auto-Purchase</span>
              }
              @if (s.hasCredentials) {
                <span class="badge badge-neutral">Credentials Encrypted</span>
              }
            </div>
            <div style="margin-top: 0.3rem;">
              <a [href]="s.baseUrl" target="_blank" rel="noopener noreferrer" class="muted" translate="no">{{ s.baseUrl }}</a>
            </div>
          </div>

          @if (canManage()) {
            <div class="row">
              <button
                type="button"
                class="btn btn-secondary btn-sm"
                [attr.aria-label]="'Move ' + s.name + ' higher in priority'"
                [disabled]="idx === 0"
                (click)="move(idx, -1)"
              >
                ↑
              </button>
              <button
                type="button"
                class="btn btn-secondary btn-sm"
                [attr.aria-label]="'Move ' + s.name + ' lower in priority'"
                [disabled]="idx === stores().length - 1"
                (click)="move(idx, 1)"
              >
                ↓
              </button>
              <button type="button" class="btn btn-danger btn-sm" (click)="deleteStore(s)">{{ 'common.delete' | t }}</button>
            </div>
          }
        </div>
      } @empty {
        <div class="card"><p class="muted" style="margin: 0;">{{ 'common.empty' | t }}</p></div>
      }
    </div>
  `,
})
export class StoresComponent implements OnInit {
  private readonly storesApi = inject(StoresApiService);
  private readonly auth = inject(AuthService);
  private readonly toast = inject(ToastService);
  private readonly confirmDialog = inject(ConfirmDialogService);
  private readonly i18n = inject(I18nService);

  readonly countries = signal<CountryResponse[]>([]);
  readonly stores = signal<StoreResponse[]>([]);
  readonly selectedCountry = signal('SV');
  readonly showAdd = signal(false);
  readonly saving = signal(false);
  readonly priorityDirty = signal(false);

  readonly canManage = computed(
    () => this.auth.hasRole('TenantAdmin') || (this.auth.hasRole('AppAdmin') && !!this.auth.user()?.tenantId),
  );
  readonly isPlatformAdminWithoutTenant = computed(
    () => this.auth.hasRole('AppAdmin') && !this.auth.user()?.tenantId,
  );

  name = '';
  baseUrl = '';
  countryCode = 'SV';
  lookupPriority = 1;
  autoPurchaseEnabled = false;
  accountUsername = '';
  accountSecret = '';

  ngOnInit(): void {
    this.storesApi.listCountries().subscribe({
      next: (list) => this.countries.set(list),
    });
    this.load();
  }

  load(): void {
    this.storesApi.listStores(this.selectedCountry(), 1, 50).subscribe({
      next: (res) => {
        this.stores.set(res.items);
        this.priorityDirty.set(false);
        this.lookupPriority = res.items.length + 1;
      },
      error: () => this.toast.show('Could not load stores.', 'error'),
    });
  }

  createStore(): void {
    if (!this.name.trim() || !this.baseUrl.trim()) {
      return;
    }
    this.saving.set(true);
    this.storesApi
      .createStore({
        name: this.name.trim(),
        baseUrl: this.baseUrl.trim(),
        countryCode: this.countryCode,
        lookupPriority: Number(this.lookupPriority) || 1,
        isEnabled: true,
        autoPurchaseEnabled: this.autoPurchaseEnabled,
        accountUsername: this.accountUsername.trim() || null,
        accountSecret: this.accountSecret.trim() || null,
      })
      .subscribe({
        next: () => {
          this.saving.set(false);
          this.showAdd.set(false);
          this.name = '';
          this.baseUrl = '';
          this.accountUsername = '';
          this.accountSecret = '';
          this.toast.show('Store added.', 'success');
          this.load();
        },
        error: (err: { error?: { detail?: string } }) => {
          this.saving.set(false);
          const msg = err?.error?.detail || 'Could not save store. Check the catalog URL and try again.';
          this.toast.show(msg, 'error');
        },
      });
  }

  move(index: number, delta: number): void {
    const next = [...this.stores()];
    const target = index + delta;
    if (target < 0 || target >= next.length) {
      return;
    }
    [next[index], next[target]] = [next[target], next[index]];
    const reindexed = next.map((item, idx) => ({ ...item, lookupPriority: idx + 1 }));
    this.stores.set(reindexed);
    this.priorityDirty.set(true);
  }

  savePriorities(): void {
    const items = this.stores().map((s, idx) => ({ storeId: s.id, lookupPriority: idx + 1 }));
    this.storesApi.reorderPriorities(items).subscribe({
      next: () => {
        this.priorityDirty.set(false);
        this.toast.show('Store priority order saved.', 'success');
        this.load();
      },
      error: () => this.toast.show('Could not save priority order.', 'error'),
    });
  }

  async deleteStore(store: StoreResponse): Promise<void> {
    const accepted = await this.confirmDialog.confirm({
      title: this.i18n.translate('confirm.removeStoreTitle'),
      message: this.i18n.translate('confirm.removeStoreMessage').replace('{name}', store.name),
      confirmLabel: this.i18n.translate('common.delete'),
      cancelLabel: this.i18n.translate('common.cancel'),
      tone: 'danger',
    });
    if (!accepted) {
      return;
    }
    this.storesApi.deleteStore(store.id).subscribe({
      next: () => {
        this.toast.show(`Removed ${store.name}.`, 'info');
        this.load();
      },
      error: () => this.toast.show('Could not remove store.', 'error'),
    });
  }
}
