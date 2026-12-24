import { Routes } from '@angular/router';
import { authGuard, roleGuard } from './core/auth/auth.guard';
import { ShellComponent } from './core/shell/shell.component';
import { unsavedChangesGuard } from './shared/guards/unsaved-changes.guard';

export const routes: Routes = [
  {
    path: 'login',
    loadComponent: () => import('./features/auth/login.component').then((m) => m.LoginComponent),
  },
  {
    path: '',
    component: ShellComponent,
    canActivate: [authGuard],
    children: [
      {
        path: '',
        loadComponent: () => import('./features/home/dashboard.component').then((m) => m.DashboardComponent),
      },
      {
        path: 'orders',
        canActivate: [roleGuard('AppAdmin', 'TenantAdmin', 'Approver', 'Technician')],
        loadComponent: () => import('./features/orders/order-list.component').then((m) => m.OrderListComponent),
      },
      {
        path: 'orders/:id',
        canActivate: [roleGuard('AppAdmin', 'TenantAdmin', 'Approver', 'Technician')],
        canDeactivate: [unsavedChangesGuard],
        loadComponent: () => import('./features/orders/order-detail.component').then((m) => m.OrderDetailComponent),
      },
      {
        path: 'stores',
        canActivate: [roleGuard('AppAdmin', 'TenantAdmin', 'Approver', 'Technician')],
        loadComponent: () => import('./features/stores/stores.component').then((m) => m.StoresComponent),
      },
      {
        path: 'ai-providers',
        canActivate: [roleGuard('AppAdmin', 'TenantAdmin', 'Approver', 'Technician')],
        loadComponent: () => import('./features/ai-providers/ai-providers.component').then((m) => m.AiProvidersComponent),
      },
      {
        path: 'admin/users',
        canActivate: [roleGuard('AppAdmin', 'TenantAdmin')],
        loadComponent: () => import('./features/admin/users.component').then((m) => m.UsersComponent),
      },
      {
        path: 'admin/audit-logs',
        canActivate: [roleGuard('AppAdmin', 'TenantAdmin')],
        loadComponent: () => import('./features/admin/audit-logs.component').then((m) => m.AuditLogsComponent),
      },
    ],
  },
  { path: '**', redirectTo: '' },
];
