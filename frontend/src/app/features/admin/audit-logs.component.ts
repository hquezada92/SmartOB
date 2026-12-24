import { DatePipe } from '@angular/common';
import { Component, OnInit, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { AdminApiService } from '../../core/api/admin-api.service';
import { AuditLogResponse } from '../../core/api/api.models';
import { TranslatePipe } from '../../shared/pipes/translate.pipe';

@Component({
  selector: 'app-audit-logs',
  standalone: true,
  imports: [FormsModule, DatePipe, TranslatePipe],
  template: `
    <div class="page-header">
      <h1>{{ 'audit.title' | t }}</h1>
      <div class="field" style="margin-bottom: 0; min-width: 210px;">
        <label for="auditEntityFilter">Entity Type</label>
        <select
          id="auditEntityFilter"
          class="select"
          [ngModel]="entityFilter()"
          (ngModelChange)="entityFilter.set($event); load()"
        >
          <option value="">All Entities</option>
          <option value="Order">Order</option>
          <option value="OrderItem">OrderItem</option>
          <option value="StoreConfig">StoreConfig</option>
          <option value="AiProviderConfig">AiProviderConfig</option>
          <option value="ApplicationUser">ApplicationUser</option>
        </select>
      </div>
    </div>

    <div class="card table-wrap">
      <table>
        <thead>
          <tr>
            <th>Time (UTC)</th>
            <th>Action</th>
            <th>Entity</th>
            <th>Changed Fields / Details</th>
            <th>Correlation ID</th>
          </tr>
        </thead>
        <tbody>
          @for (log of logs(); track log.id) {
            <tr>
              <td class="muted num">{{ log.occurredAt | date:'short' }}</td>
              <td><span class="badge badge-neutral" translate="no">{{ log.action }}</span></td>
              <td translate="no">{{ log.entityType }}</td>
              <td class="muted">{{ log.changedFields || log.details || '—' }}</td>
              <td class="muted"><code translate="no">{{ log.correlationId || '—' }}</code></td>
            </tr>
          } @empty {
            <tr><td colspan="5" class="muted">{{ 'common.empty' | t }}</td></tr>
          }
        </tbody>
      </table>
    </div>
  `,
})
export class AuditLogsComponent implements OnInit {
  private readonly adminApi = inject(AdminApiService);

  readonly logs = signal<AuditLogResponse[]>([]);
  readonly entityFilter = signal('');

  ngOnInit(): void {
    this.load();
  }

  load(): void {
    this.adminApi.listAuditLogs(1, 50, this.entityFilter() || undefined).subscribe({
      next: (res) => this.logs.set(res.items),
    });
  }
}
