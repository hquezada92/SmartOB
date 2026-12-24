import { Component, HostListener, inject } from '@angular/core';
import { TranslatePipe } from '../pipes/translate.pipe';
import { ConfirmDialogService } from './confirm-dialog.service';

@Component({
  selector: 'app-confirm-dialog',
  standalone: true,
  imports: [TranslatePipe],
  template: `
    @if (dialog.pending(); as d) {
      <div
        class="confirm-backdrop"
        (click)="dialog.cancel()"
        data-testid="confirm-dialog-backdrop"
      >
        <div
          class="confirm-modal card"
          role="alertdialog"
          aria-modal="true"
          aria-labelledby="confirm-dialog-title"
          aria-describedby="confirm-dialog-message"
          (click)="$event.stopPropagation()"
          data-testid="confirm-dialog"
        >
          <div class="confirm-header">
            <span
              class="confirm-icon"
              [class.confirm-icon-danger]="d.tone !== 'primary'"
              aria-hidden="true"
            >
              {{ d.tone === 'primary' ? '?' : '!' }}
            </span>
            <h2 id="confirm-dialog-title" class="confirm-title">{{ d.title }}</h2>
          </div>

          <p id="confirm-dialog-message" class="confirm-message">{{ d.message }}</p>

          <div class="confirm-actions">
            <button
              type="button"
              class="btn btn-secondary"
              (click)="dialog.cancel()"
              data-testid="confirm-cancel-btn"
            >
              {{ d.cancelLabel || ('common.cancel' | t) }}
            </button>
            <button
              type="button"
              class="btn"
              [class]="d.tone === 'primary' ? 'btn-primary' : 'btn-danger'"
              (click)="dialog.accept()"
              data-testid="confirm-accept-btn"
            >
              {{ d.confirmLabel || ('common.confirm' | t) }}
            </button>
          </div>
        </div>
      </div>
    }
  `,
  styles: `
    .confirm-backdrop {
      position: fixed;
      inset: 0;
      z-index: 2000;
      background: rgba(15, 20, 24, 0.58);
      backdrop-filter: blur(3px);
      display: flex;
      align-items: center;
      justify-content: center;
      padding: 1rem;
      animation: fade-in 120ms ease-out;
    }
    .confirm-modal {
      width: 100%;
      max-width: 420px;
      padding: 1.4rem;
      box-shadow: var(--shadow-md);
      border: 1px solid var(--border-strong);
      animation: pop-in 140ms ease-out;
    }
    .confirm-header {
      display: flex;
      align-items: center;
      gap: 0.7rem;
      margin-bottom: 0.65rem;
    }
    .confirm-icon {
      width: 32px;
      height: 32px;
      border-radius: 999px;
      background: var(--brand-soft);
      color: var(--brand);
      font-family: var(--font-display);
      font-weight: 700;
      font-size: 1rem;
      display: inline-flex;
      align-items: center;
      justify-content: center;
      flex-shrink: 0;
    }
    .confirm-icon-danger {
      background: rgba(220, 38, 38, 0.14);
      color: var(--danger);
    }
    .confirm-title {
      margin: 0;
      font-size: 1.08rem;
      line-height: 1.3;
    }
    .confirm-message {
      margin: 0 0 1.25rem;
      color: var(--text-secondary);
      font-size: 0.92rem;
      line-height: 1.5;
    }
    .confirm-actions {
      display: flex;
      justify-content: flex-end;
      gap: 0.65rem;
    }
    @keyframes fade-in {
      from { opacity: 0; }
      to { opacity: 1; }
    }
    @keyframes pop-in {
      from { opacity: 0; transform: scale(0.96); }
      to { opacity: 1; transform: scale(1); }
    }
  `,
})
export class ConfirmDialogComponent {
  readonly dialog = inject(ConfirmDialogService);

  @HostListener('document:keydown.escape')
  onEscape(): void {
    if (this.dialog.pending()) {
      this.dialog.cancel();
    }
  }
}
