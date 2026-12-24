using System.Diagnostics;
using Microsoft.Extensions.Logging;
using SmartOB.SharedKernel.Common.Results;
using SmartOB.SharedKernel.Diagnostics;

namespace SmartOB.SharedKernel.Cqrs;

public sealed class TelemetryPipelineBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    private const double SlowRequestThresholdMs = 500.0;
    private readonly ILogger<TelemetryPipelineBehavior<TRequest, TResponse>> _logger;

    public TelemetryPipelineBehavior(ILogger<TelemetryPipelineBehavior<TRequest, TResponse>> logger) =>
        _logger = logger;

    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        var requestName = typeof(TRequest).Name;
        using var activity = SmartObTelemetry.ActivitySource.StartActivity($"CQRS {requestName}");
        activity?.SetTag("cqrs.request_name", requestName);

        var start = Stopwatch.GetTimestamp();
        try
        {
            var response = await next();
            var elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;

            var outcome = "success";
            if (response is Result result && result.IsFailure)
            {
                outcome = "failure";
                var errorCode = result.Errors.FirstOrDefault()?.Code ?? "unknown";
                activity?.SetTag("cqrs.error_code", errorCode);
                _logger.LogInformation(
                    "CQRS request {RequestName} returned failure {ErrorCode} in {ElapsedMs:F1} ms",
                    requestName,
                    errorCode,
                    elapsedMs);
            }

            RecordMetrics(requestName, outcome, elapsedMs);
            if (elapsedMs >= SlowRequestThresholdMs)
            {
                _logger.LogWarning(
                    "Slow CQRS request {RequestName} completed ({Outcome}) in {ElapsedMs:F1} ms",
                    requestName,
                    outcome,
                    elapsedMs);
            }

            return response;
        }
        catch (Exception ex)
        {
            var elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            activity?.SetStatus(ActivityStatusCode.Error, ex.GetType().Name);
            RecordMetrics(requestName, "exception", elapsedMs);
            _logger.LogError(
                ex,
                "Unhandled exception in CQRS request {RequestName} after {ElapsedMs:F1} ms",
                requestName,
                elapsedMs);
            throw;
        }
    }

    private static void RecordMetrics(string requestName, string outcome, double elapsedMs)
    {
        var tags = new TagList
        {
            { "request_name", requestName },
            { "outcome", outcome },
        };
        SmartObTelemetry.CqrsRequestsTotal.Add(1, tags);
        SmartObTelemetry.CqrsRequestDurationMs.Record(elapsedMs, tags);
    }
}
