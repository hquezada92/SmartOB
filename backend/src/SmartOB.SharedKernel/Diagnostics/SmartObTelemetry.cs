using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace SmartOB.SharedKernel.Diagnostics;

public static class SmartObTelemetry
{
    public const string SourceName = "SmartOB.Application";

    public static readonly ActivitySource ActivitySource = new(SourceName);
    public static readonly Meter Meter = new(SourceName);

    public static readonly Counter<long> CqrsRequestsTotal =
        Meter.CreateCounter<long>("smartob.cqrs.requests", description: "Total CQRS requests processed.");

    public static readonly Histogram<double> CqrsRequestDurationMs =
        Meter.CreateHistogram<double>("smartob.cqrs.request.duration", unit: "ms", description: "CQRS execution duration in ms.");
}
