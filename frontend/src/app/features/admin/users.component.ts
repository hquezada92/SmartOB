import { DatePipe } from '@angular/common';
import { Component, OnInit, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { AdminApiService } from '../../core/api/admin-api.service';
import { UserProfileResponse } from '../../core/api/api.models';
import { TranslatePipe } from '../../shared/pipes/translate.pipe';
import { ToastService } from '../../shared/ui/toast.service';

@Component({
  selector: 'app-users',
  standalone: true,
  imports: [FormsModule, DatePipe, TranslatePipe],
  template: `
    <div class="page-header">
      <h1>{{ 'users.title' | t }}</h1>
      <button type="button" class="btn btn-primary" (click)="showAdd.set(!showAdd())">{{ 'users.add' | t }}</button>
    </div>

    @if (showAdd()) {
      <form class="card" style="margin-bottom: 1.15rem;" (ngSubmit)="createUser()">
        <div class="grid-2">
          <div class="field">
            <label for="userFullName">Full Name</label>
            <input id="userFullName" class="input" name="fullName" required autocomplete="name" [(ngModel)]="fullName" placeholder="Carlos Méndez…" />
          </div>
          <div class="field">
            <label for="userEmail">Work Email</label>
            <input
              id="userEmail"
              class="input"
              name="email"
              type="email"
              required
              spellcheck="false"
              autocomplete="off"
              [(ngModel)]="email"
              placeholder="carlos@company.sv…"
            />
          </div>
          <div class="field">
            <label for="userPassword">Initial Password</label>
            <input id="userPassword" class="input" name="password" type="password" required [(ngModel)]="password" autocomplete="new-password" />
          </div>
          <div class="field">
            <label for="userRole">Role</label>
            <select id="userRole" class="select" name="role" [(ngModel)]="role">
              <option value="Technician">Technician</option>
              <option value="Approver">Approver</option>
              <option value="TenantAdmin">TenantAdmin</option>
            </select>
          </div>
        </div>
        <div class="row">
          <button type="submit" class="btn btn-primary" [disabled]="saving()">{{ 'users.add' | t }}</button>
          <button type="button" class="btn btn-secondary" (click)="showAdd.set(false)">{{ 'common.cancel' | t }}</button>
        </div>
      </form>
    }

    <div class="card table-wrap">
      <table>
        <thead>
          <tr>
            <th>Name</th>
            <th>Email</th>
            <th>Roles</th>
            <th>Status</th>
            <th>Created</th>
            <th>Action</th>
          </tr>
        </thead>
        <tbody>
          @for (u of users(); track u.id) {
            <tr>
              <td><strong>{{ u.fullName }}</strong></td>
              <td translate="no">{{ u.email }}</td>
              <td><span class="badge badge-brand">{{ u.roles.join(', ') }}</span></td>
              <td>
                <span class="badge" [class]="u.isActive ? 'badge-success' : 'badge-danger'">
                  {{ u.isActive ? 'Active' : 'Disabled' }}
                </span>
              </td>
              <td class="muted num">{{ u.createdAt | date:'shortDate' }}</td>
              <td>
                <button type="button" class="btn btn-secondary btn-sm" (click)="toggleStatus(u)">
                  {{ u.isActive ? 'Disable' : 'Enable' }}
                </button>
              </td>
            </tr>
          } @empty {
            <tr><td colspan="6" class="muted">{{ 'common.empty' | t }}</td></tr>
          }
        </tbody>
      </table>
    </div>
  `,
})
export class UsersComponent implements OnInit {
  private readonly adminApi = inject(AdminApiService);
  private readonly toast = inject(ToastService);

  readonly users = signal<UserProfileResponse[]>([]);
  readonly showAdd = signal(false);
  readonly saving = signal(false);

  fullName = '';
  email = '';
  password = '';
  role = 'Technician';

  ngOnInit(): void {
    this.load();
  }

  load(): void {
    this.adminApi.listUsers().subscribe({
      next: (res) => this.users.set(res.items),
      error: () => this.toast.show('Could not load users.', 'error'),
    });
  }

  createUser(): void {
    this.saving.set(true);
    this.adminApi
      .createUser({ email: this.email.trim(), fullName: this.fullName.trim(), password: this.password, role: this.role })
      .subscribe({
        next: () => {
          this.saving.set(false);
          this.showAdd.set(false);
          this.email = '';
          this.fullName = '';
          this.password = '';
          this.toast.show('User created.', 'success');
          this.load();
        },
        error: () => {
          this.saving.set(false);
          this.toast.show('Could not create user. Use an 8+ char password with uppercase, digit, and symbol.', 'error');
        },
      });
  }

  toggleStatus(user: UserProfileResponse): void {
    this.adminApi.setUserStatus(user.id, !user.isActive).subscribe({
      next: () => {
        this.toast.show('User status updated.', 'success');
        this.load();
      },
      error: () => this.toast.show('Could not update user status.', 'error'),
    });
  }
}
