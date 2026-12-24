import { TestBed } from '@angular/core/testing';
import { ActivatedRouteSnapshot, RouterStateSnapshot } from '@angular/router';
import { ConfirmDialogService } from '../ui/confirm-dialog.service';
import { HasUnsavedChanges, unsavedChangesGuard } from './unsaved-changes.guard';

describe('unsavedChangesGuard', () => {
  const route = {} as ActivatedRouteSnapshot;
  const state = {} as RouterStateSnapshot;

  it('allows navigation when component has no unsaved changes', () => {
    const clean: HasUnsavedChanges = { hasUnsavedChanges: () => false };
    const result = TestBed.runInInjectionContext(() => unsavedChangesGuard(clean, route, state, state));
    expect(result).toBe(true);
  });

  it('prompts user via ConfirmDialogService when component has unsaved changes', async () => {
    const dialog = TestBed.inject(ConfirmDialogService);
    const spy = vi.spyOn(dialog, 'confirm').mockResolvedValue(false);
    const dirty: HasUnsavedChanges = { hasUnsavedChanges: () => true };

    const result = await TestBed.runInInjectionContext(() => unsavedChangesGuard(dirty, route, state, state));
    expect(result).toBe(false);
    expect(spy).toHaveBeenCalled();
    spy.mockRestore();
  });
});
