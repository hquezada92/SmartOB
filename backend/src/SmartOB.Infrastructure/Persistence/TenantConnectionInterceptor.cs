using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using SmartOB.SharedKernel.Abstractions;

namespace SmartOB.Infrastructure.Persistence;

public sealed class TenantConnectionInterceptor : DbConnectionInterceptor
{
    private const string SetCommandText =
        "SELECT set_config('app.bypass_rls', @bypass, false), set_config('app.tenant_id', @tenant, false);";

    private readonly ITenantContext _tenantContext;

    public TenantConnectionInterceptor(ITenantContext tenantContext) => _tenantContext = tenantContext;

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        using var cmd = CreateCommand(connection);
        cmd.ExecuteNonQuery();
    }

    public override async Task ConnectionOpenedAsync(
        DbConnection connection,
        ConnectionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        await using var cmd = CreateCommand(connection);
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private DbCommand CreateCommand(DbConnection connection)
    {
        var cmd = connection.CreateCommand();
        cmd.CommandText = SetCommandText;

        var bypass = cmd.CreateParameter();
        bypass.ParameterName = "@bypass";
        bypass.Value = _tenantContext.IgnoreTenantFilter ? "on" : "off";

        var tenant = cmd.CreateParameter();
        tenant.ParameterName = "@tenant";
        tenant.Value = (_tenantContext.TenantId ?? Guid.Empty).ToString();

        cmd.Parameters.Add(bypass);
        cmd.Parameters.Add(tenant);
        return cmd;
    }
}
