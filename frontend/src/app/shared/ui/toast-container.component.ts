import { Component, inject } from '@angular/core';
import { ToastService } from './toast.service';

@Component({
  selector: 'app-toast-container',
  standalone: true,
  template: `
    <div class="toast-stack" aria-live="polite">
      @for (t of toast.messages(); track t.id) {
        <button
          type="button"
          class="toast"
          [class]="'toast toast-' + t.kind"
          aria-label="Dismiss notification"
          (click)="toast.dismiss(t.id)"
        >
          {{ t.text }}
        </button>
      }
    </div>
  `,
  styles: `
    .toast-stack {
      position: fixed;
      right: 1rem;
      bottom: calc(4.75rem + env(safe-area-inset-bottom));
      display: flex;
      flex-direction: column;
      gap: 0.5rem;
      z-index: 9999;
      max-width: 340px;
    }
    .toast {
      border: 0;
      text-align: left;
      padding: 0.75rem 1rem;
      border-radius: var(--radius-sm);
      font-family: var(--font-body);
      font-size: 0.88rem;
      font-weight: 600;
      box-shadow: var(--shadow-md);
      cursor: pointer;
    }
    .toast-info { background: var(--text-primary); color: var(--bg-surface); }
    .toast-success { background: var(--success); color: #ffffff; }
    .toast-error { background: var(--danger); color: #ffffff; }
  `,
})
export class ToastContainerComponent {
  readonly toast = inject(ToastService);
}
