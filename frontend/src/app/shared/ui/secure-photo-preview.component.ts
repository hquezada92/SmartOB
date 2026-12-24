import { Component, OnDestroy, effect, inject, input, signal } from '@angular/core';
import { OrdersApiService } from '../../core/api/orders-api.service';

@Component({
  selector: 'app-secure-photo-preview',
  standalone: true,
  template: `
    @if (loading()) {
      <div class="photo-box muted">Loading…</div>
    } @else if (objectUrl()) {
      <img [src]="objectUrl()!" [alt]="alt()" width="112" height="112" loading="lazy" class="photo-img" />
    } @else {
      <div class="photo-box muted">No photo</div>
    }
  `,
  styles: `
    .photo-box {
      width: 112px;
      height: 112px;
      border-radius: var(--radius-sm);
      border: 1px dashed var(--border-subtle);
      display: flex;
      align-items: center;
      justify-content: center;
      font-size: 0.78rem;
      background: var(--bg-subtle);
      flex-shrink: 0;
    }
    .photo-img {
      width: 112px;
      height: 112px;
      object-fit: cover;
      border-radius: var(--radius-sm);
      border: 1px solid var(--border-subtle);
      flex-shrink: 0;
    }
  `,
})
export class SecurePhotoPreviewComponent implements OnDestroy {
  private readonly ordersApi = inject(OrdersApiService);

  readonly orderId = input.required<string>();
  readonly itemId = input.required<string>();
  readonly version = input<number>(0);
  readonly alt = input<string>('Item photo');

  readonly loading = signal(false);
  readonly objectUrl = signal<string | null>(null);

  // Plain field (not a signal) so revoking inside effect never creates a self-triggering reactive loop.
  private currentUrl: string | null = null;

  constructor() {
    effect((onCleanup) => {
      const oId = this.orderId();
      const iId = this.itemId();
      void this.version();

      this.loading.set(true);
      const sub = this.ordersApi.downloadPhoto(oId, iId).subscribe({
        next: (blob) => {
          this.revokeCurrent();
          const url = URL.createObjectURL(blob);
          this.currentUrl = url;
          this.objectUrl.set(url);
          this.loading.set(false);
        },
        error: () => {
          this.loading.set(false);
        },
      });

      onCleanup(() => {
        sub.unsubscribe();
      });
    });
  }

  ngOnDestroy(): void {
    this.revokeCurrent();
    this.objectUrl.set(null);
  }

  private revokeCurrent(): void {
    if (this.currentUrl) {
      URL.revokeObjectURL(this.currentUrl);
      this.currentUrl = null;
    }
  }
}
