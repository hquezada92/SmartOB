using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using SmartOB.SharedKernel.Diagnostics;

namespace SmartOB.Api.Diagnostics;

public static class ObservabilityExtensions
{
    public static WebApplicationBuilder AddSmartObObservability(this WebApplicationBuilder builder)
    {
        var serviceName = builder.Configuration["Observability:ServiceName"] ?? "SmartOB.Api";
        var otlpEndpoint = builder.Configuration["Observability:OtlpEndpoint"];
        var useConsoleExporter = builder.Configuration.GetValue("Observability:ConsoleExporter", false);
        var useJsonLogs = builder.Configuration.GetValue("Observability:JsonConsoleLogs", !builder.Environment.IsDevelopment());

        if (useJsonLogs)
        {
            builder.Logging.ClearProviders();
            builder.Logging.AddJsonConsole(o =>
            {
                o.IncludeScopes = true;
                o.UseUtcTimestamp = true;
                o.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";
            });
        }

        builder.Services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService(serviceName))
            .WithTracing(t =>
            {
                t.AddSource(SmartObTelemetry.SourceName)
                    .AddSource("Npgsql")
                    .AddAspNetCoreInstrumentation(o =>
                        o.Filter = ctx => !ctx.Request.Path.StartsWithSegments("/health")
                                          && !ctx.Request.Path.StartsWithSegments("/ready"))
                    .AddHttpClientInstrumentation();

                if (!string.IsNullOrWhiteSpace(otlpEndpoint))
                {
                    t.AddOtlpExporter(o => o.Endpoint = new Uri(otlpEndpoint));
                }

                if (useConsoleExporter)
                {
                    t.AddConsoleExporter();
                }
            })
            .WithMetrics(m =>
            {
                m.AddMeter(SmartObTelemetry.SourceName)
                    .AddAspNetCoreInstrumentation()
                    .AddHttpClientInstrumentation()
                    .AddRuntimeInstrumentation();

                if (!string.IsNullOrWhiteSpace(otlpEndpoint))
                {
                    m.AddOtlpExporter(o => o.Endpoint = new Uri(otlpEndpoint));
                }

                if (useConsoleExporter)
                {
                    m.AddConsoleExporter();
                }
            });

        return builder;
    }
}
