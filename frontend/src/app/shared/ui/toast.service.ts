import { Injectable, signal } from '@angular/core';

export interface ToastMessage {
  id: number;
  text: string;
  kind: 'info' | 'success' | 'error';
}

@Injectable({ providedIn: 'root' })
export class ToastService {
  private nextId = 1;
  private readonly list = signal<ToastMessage[]>([]);
  readonly messages = this.list.asReadonly();

  show(text: string, kind: 'info' | 'success' | 'error' = 'info'): void {
    const id = this.nextId++;
    this.list.update((curr) => [...curr, { id, text, kind }]);
    setTimeout(() => this.dismiss(id), 4000);
  }

  dismiss(id: number): void {
    this.list.update((curr) => curr.filter((m) => m.id !== id));
  }
}
