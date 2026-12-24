import { CurrencyPipe, DatePipe } from '@angular/common';
import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { AiProviderKind, AiProviderResponse } from '../../core/api/api.models';
import { AiProvidersApiService } from '../../core/api/ai-providers-api.service';
import { AuthService } from '../../core/auth/auth.service';
import { I18nService } from '../../core/i18n/i18n.service';
import { TranslatePipe } from '../../shared/pipes/translate.pipe';
import { ConfirmDialogService } from '../../shared/ui/confirm-dialog.service';
import { ToastService } from '../../shared/ui/toast.service';

@Component({
  selector: 'app-ai-providers',
  standalone: true,
  imports: [FormsModule, CurrencyPipe, DatePipe, TranslatePipe],
  template: `
    <div class="page-header">
      <h1>{{ 'ai.title' | t }}</h1>
      @if (canManage()) {
        <button type="button" class="btn btn-primary" (click)="openCreate()" data-testid="add-ai-btn">
          {{ 'ai.add' | t }}
        </button>
      }
    </div>

    @if (isPlatformAdminWithoutTenant()) {
      <div class="card" style="margin-bottom: 1rem; border-left: 4px solid var(--warning);">
        <strong>Platform Admin view:</strong> Sign in as a <code>TenantAdmin</code> (for example, <code translate="no">admin&#64;demo.smartob.local</code>) to add or edit organization AI providers.
      </div>
    }

    @if (showForm() && canManage()) {
      <form class="card" style="margin-bottom: 1.15rem;" (ngSubmit)="save()">
        <h2 style="margin: 0 0 0.85rem; font-size: 1.08rem;">
          {{ editingId() ? 'Edit AI Provider' : ('ai.add' | t) }}
        </h2>
        <div class="grid-2">
          <div class="field">
            <label for="aiName">Display Name</label>
            <input id="aiName" class="input" name="name" required autocomplete="off" [(ngModel)]="name" placeholder="Google Gemini…" />
          </div>
          <div class="field">
            <label for="aiProviderKind">Provider</label>
            <select id="aiProviderKind" class="select" name="providerKind" [(ngModel)]="providerKind">
              <option value="Gemini">Google Gemini</option>
              <option value="OpenAi">OpenAI (ChatGPT)</option>
              <option value="OpenCode">OpenCode / OpenAI-Compatible</option>
              <option value="Simulated">Dev Simulator</option>
            </select>
          </div>
          <div class="field">
            <label for="aiModelName">Model Name</label>
            <input
              id="aiModelName"
              class="input"
              name="modelName"
              required
              spellcheck="false"
              autocomplete="off"
              [(ngModel)]="modelName"
              placeholder="gemini-2.5-flash / gemini-3.8-flash…"
            />
            @if (editingId()) {
              <div class="row" style="margin-top: 0.4rem;">
                <button
                  type="button"
                  class="btn btn-secondary btn-sm"
                  [disabled]="loadingModels()"
                  (click)="loadAvailableModels()"
                >
                  {{ loadingModels() ? 'Loading models…' : 'Load Available Models from API' }}
                </button>
                @if (availableModels().length > 0) {
                  <select
                    class="select"
                    aria-label="Choose discovered model"
                    style="max-width: 280px;"
                    [ngModel]="modelName"
                    [ngModelOptions]="{ standalone: true }"
                    (ngModelChange)="modelName = $event"
                  >
                    @for (m of availableModels(); track m) {
                      <option [value]="m">{{ m }}</option>
                    }
                  </select>
                }
              </div>
            }
          </div>
          <div class="field">
            <label for="aiBaseUrl">Custom Base URL (optional)</label>
            <input
              id="aiBaseUrl"
              class="input"
              name="baseUrl"
              type="url"
              spellcheck="false"
              autocomplete="off"
              [(ngModel)]="baseUrl"
              placeholder="https://api.openai.com…"
            />
          </div>
          <div class="field">
            <label for="aiApiKey">
              {{ editingId() ? 'New API Key (leave blank to keep current)' : 'API Key (Encrypted at Rest)' }}
            </label>
            <input
              id="aiApiKey"
              class="input"
              name="apiKey"
              type="password"
              [required]="!editingId()"
              [(ngModel)]="apiKey"
              autocomplete="new-password"
            />
          </div>
          @if (!editingId()) {
            <div class="field" style="justify-content: flex-end;">
              <label for="aiSetActive" class="row" style="cursor: pointer; min-height: 44px;">
                <input id="aiSetActive" type="checkbox" name="setActive" [(ngModel)]="setActive" />
                <span>Set as Active Provider</span>
              </label>
            </div>
          }
        </div>
        <div class="row">
          <button type="submit" class="btn btn-primary" [disabled]="saving()">
            {{ editingId() ? ('common.save' | t) : 'Save API Key' }}
          </button>
          <button type="button" class="btn btn-secondary" (click)="closeForm()">{{ 'common.cancel' | t }}</button>
        </div>
      </form>
    }

    <div class="grid-2">
      @for (p of providers(); track p.id) {
        <div class="card" [style.borderColor]="p.isActive ? 'var(--brand)' : null">
          <div class="between">
            <div class="row">
              <strong>{{ p.name }}</strong>
              <span class="badge badge-neutral">{{ p.providerKind }}</span>
            </div>
            @if (p.isActive) {
              <span class="badge badge-success">{{ 'ai.active' | t }}</span>
            }
          </div>

          <div class="row muted" style="margin: 0.45rem 0;">
            <span>Model: <code translate="no">{{ p.modelName }}</code></span>
            <span>Key: <code translate="no">{{ p.apiKeyHint }}</code></span>
          </div>

          <div class="row" style="margin-bottom: 0.7rem;">
            <span class="badge" [class]="p.status === 'Healthy' ? 'badge-success' : p.status === 'Error' ? 'badge-danger' : 'badge-neutral'">
              {{ p.status }}
            </span>
            @if (p.remainingCredits !== null) {
              <span class="badge badge-brand num">
                {{ 'ai.credits' | t }}: {{ p.remainingCredits | currency:(p.creditsCurrency || 'USD') }}
              </span>
            }
            @if (p.lastCheckedAt) {
              <span class="muted num" style="font-size: 0.78rem;">{{ p.lastCheckedAt | date:'short' }}</span>
            }
          </div>

          @if (p.lastStatusMessage) {
            <div class="muted" style="font-size: 0.82rem; margin-bottom: 0.7rem;">{{ p.lastStatusMessage }}</div>
          }

          @if (canManage()) {
            <div class="row">
              @if (!p.isActive) {
                <button type="button" class="btn btn-primary btn-sm" (click)="activate(p)">{{ 'ai.setActive' | t }}</button>
              }
              <button type="button" class="btn btn-secondary btn-sm" (click)="openEdit(p)">Edit</button>
              <button type="button" class="btn btn-secondary btn-sm" (click)="checkStatus(p)">
                {{ 'ai.checkStatus' | t }}
              </button>
              <button type="button" class="btn btn-danger btn-sm" (click)="remove(p)">{{ 'common.delete' | t }}</button>
            </div>
          }
        </div>
      } @empty {
        <div class="card"><p class="muted" style="margin: 0;">{{ 'common.empty' | t }}</p></div>
      }
    </div>
  `,
})
export class AiProvidersComponent implements OnInit {
  private readonly aiApi = inject(AiProvidersApiService);
  private readonly auth = inject(AuthService);
  private readonly toast = inject(ToastService);
  private readonly confirmDialog = inject(ConfirmDialogService);
  private readonly i18n = inject(I18nService);

  readonly providers = signal<AiProviderResponse[]>([]);
  readonly showForm = signal(false);
  readonly editingId = signal<string | null>(null);
  readonly saving = signal(false);
  readonly loadingModels = signal(false);
  readonly availableModels = signal<string[]>([]);

  readonly canManage = computed(
    () => this.auth.hasRole('TenantAdmin') || (this.auth.hasRole('AppAdmin') && !!this.auth.user()?.tenantId),
  );
  readonly isPlatformAdminWithoutTenant = computed(
    () => this.auth.hasRole('AppAdmin') && !this.auth.user()?.tenantId,
  );

  name = '';
  providerKind: AiProviderKind = 'Gemini';
  modelName = 'gemini-3.8-flash';
  baseUrl = '';
  apiKey = '';
  setActive = true;

  ngOnInit(): void {
    this.load();
  }

  load(): void {
    this.aiApi.list().subscribe({
      next: (res) => this.providers.set(res.items),
      error: () => this.toast.show('Could not load AI providers.', 'error'),
    });
  }

  openCreate(): void {
    this.editingId.set(null);
    this.availableModels.set([]);
    this.name = '';
    this.providerKind = 'Gemini';
    this.modelName = 'gemini-3.8-flash';
    this.baseUrl = '';
    this.apiKey = '';
    this.setActive = true;
    this.showForm.set(true);
  }

  openEdit(p: AiProviderResponse): void {
    this.editingId.set(p.id);
    this.availableModels.set([]);
    this.name = p.name;
    this.providerKind = p.providerKind;
    this.modelName = p.modelName;
    this.baseUrl = p.baseUrl ?? '';
    this.apiKey = '';
    this.showForm.set(true);
  }

  closeForm(): void {
    this.showForm.set(false);
    this.editingId.set(null);
    this.availableModels.set([]);
  }

  loadAvailableModels(): void {
    const id = this.editingId();
    if (!id) {
      return;
    }
    this.loadingModels.set(true);
    this.aiApi.listModels(id).subscribe({
      next: (models) => {
        this.loadingModels.set(false);
        this.availableModels.set(models);
        if (models.length === 0) {
          this.toast.show('No models returned by this provider. Verify your API key.', 'error');
        } else {
          this.toast.show(`Loaded ${models.length} available models from provider.`, 'success');
        }
      },
      error: () => {
        this.loadingModels.set(false);
        this.toast.show('Could not fetch models from provider.', 'error');
      },
    });
  }

  save(): void {
    const id = this.editingId();
    if (!this.name.trim() || !this.modelName.trim()) {
      return;
    }
    if (!id && !this.apiKey.trim()) {
      return;
    }

    this.saving.set(true);
    const req$ = id
      ? this.aiApi.update(id, {
          name: this.name.trim(),
          providerKind: this.providerKind,
          modelName: this.modelName.trim(),
          baseUrl: this.baseUrl.trim() || null,
          apiKey: this.apiKey.trim() || null,
        })
      : this.aiApi.create({
          name: this.name.trim(),
          providerKind: this.providerKind,
          modelName: this.modelName.trim(),
          baseUrl: this.baseUrl.trim() || null,
          apiKey: this.apiKey.trim(),
          setActive: this.setActive,
        });

    req$.subscribe({
      next: () => {
        this.saving.set(false);
        this.closeForm();
        this.toast.show(id ? 'AI provider updated.' : 'AI provider saved.', 'success');
        this.load();
      },
      error: (err: { error?: { detail?: string } }) => {
        this.saving.set(false);
        const msg = err?.error?.detail || 'Could not save AI provider. Check the endpoint URL and API key.';
        this.toast.show(msg, 'error');
      },
    });
  }

  activate(p: AiProviderResponse): void {
    this.aiApi.activate(p.id).subscribe({
      next: () => {
        this.toast.show(`${p.name} is now active.`, 'success');
        this.load();
      },
      error: () => this.toast.show('Could not activate provider.', 'error'),
    });
  }

  checkStatus(p: AiProviderResponse): void {
    this.aiApi.checkStatus(p.id).subscribe({
      next: (updated) => {
        this.toast.show(
          `${updated.name}: ${updated.status}${updated.lastStatusMessage ? ' — ' + updated.lastStatusMessage : ''}`,
          updated.status === 'Healthy' ? 'success' : 'error',
        );
        this.load();
      },
      error: () => this.toast.show('Status check failed.', 'error'),
    });
  }

  async remove(p: AiProviderResponse): Promise<void> {
    const accepted = await this.confirmDialog.confirm({
      title: this.i18n.translate('confirm.removeAiTitle'),
      message: this.i18n.translate('confirm.removeAiMessage').replace('{name}', p.name),
      confirmLabel: this.i18n.translate('common.delete'),
      cancelLabel: this.i18n.translate('common.cancel'),
      tone: 'danger',
    });
    if (!accepted) {
      return;
    }
    this.aiApi.delete(p.id).subscribe({
      next: () => {
        this.toast.show(`Removed ${p.name}.`, 'info');
        this.load();
      },
      error: () => this.toast.show('Could not remove provider.', 'error'),
    });
  }
}
