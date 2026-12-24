import { inject } from '@angular/core';
import { CanDeactivateFn } from '@angular/router';
import { I18nService } from '../../core/i18n/i18n.service';
import { ConfirmDialogService } from '../ui/confirm-dialog.service';

export interface HasUnsavedChanges {
  hasUnsavedChanges(): boolean;
}

export const unsavedChangesGuard: CanDeactivateFn<HasUnsavedChanges> = (component) => {
  if (component && typeof component.hasUnsavedChanges === 'function' && component.hasUnsavedChanges()) {
    const dialog = inject(ConfirmDialogService);
    const i18n = inject(I18nService);
    return dialog.confirm({
      title: i18n.translate('confirm.unsavedTitle'),
      message: i18n.translate('confirm.unsavedMessage'),
      confirmLabel: i18n.translate('confirm.leavePage'),
      cancelLabel: i18n.translate('common.cancel'),
      tone: 'primary',
    });
  }
  return true;
};
