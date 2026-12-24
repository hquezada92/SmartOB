import { TestBed } from '@angular/core/testing';
import { ConfirmDialogService } from './confirm-dialog.service';

describe('ConfirmDialogService', () => {
  it('resolves true when accepted and clears pending dialog', async () => {
    const service = TestBed.inject(ConfirmDialogService);
    expect(service.pending()).toBeNull();

    const promise = service.confirm({
      title: 'Remove item?',
      message: 'Are you sure?',
      confirmLabel: 'Remove',
      tone: 'danger',
    });

    expect(service.pending()?.title).toBe('Remove item?');
    service.accept();

    expect(await promise).toBe(true);
    expect(service.pending()).toBeNull();
  });

  it('resolves false when cancelled', async () => {
    const service = TestBed.inject(ConfirmDialogService);
    const promise = service.confirm({
      title: 'Leave?',
      message: 'Unsaved changes will be lost.',
    });

    service.cancel();
    expect(await promise).toBe(false);
    expect(service.pending()).toBeNull();
  });
});
