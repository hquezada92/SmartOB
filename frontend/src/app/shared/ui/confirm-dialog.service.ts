import { Injectable, signal } from '@angular/core';

export interface ConfirmDialogOptions {
  title: string;
  message: string;
  confirmLabel?: string;
  cancelLabel?: string;
  tone?: 'danger' | 'primary';
}

export interface ActiveConfirmDialog extends ConfirmDialogOptions {
  resolve: (accepted: boolean) => void;
}

@Injectable({ providedIn: 'root' })
export class ConfirmDialogService {
  private readonly current = signal<ActiveConfirmDialog | null>(null);
  readonly pending = this.current.asReadonly();

  confirm(options: ConfirmDialogOptions): Promise<boolean> {
    const existing = this.current();
    if (existing) {
      existing.resolve(false);
    }

    return new Promise<boolean>((resolve) => {
      this.current.set({
        tone: 'danger',
        ...options,
        resolve,
      });
    });
  }

  accept(): void {
    const dialog = this.current();
    if (!dialog) {
      return;
    }
    this.current.set(null);
    dialog.resolve(true);
  }

  cancel(): void {
    const dialog = this.current();
    if (!dialog) {
      return;
    }
    this.current.set(null);
    dialog.resolve(false);
  }
}
