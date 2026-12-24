using System.Reflection;
using Microsoft.Extensions.DependencyInjection;

namespace SmartOB.SharedKernel.Cqrs;

public sealed class Dispatcher : ISender
{
    private static readonly MethodInfo SendCoreMethod =
        typeof(Dispatcher).GetMethod(nameof(SendCore), BindingFlags.NonPublic | BindingFlags.Instance)!;

    private readonly IServiceProvider _provider;

    public Dispatcher(IServiceProvider provider) => _provider = provider;

    public Task<TResponse> SendAsync<TResponse>(
        IRequest<TResponse> request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var core = SendCoreMethod.MakeGenericMethod(request.GetType(), typeof(TResponse));
        return (Task<TResponse>)core.Invoke(this, [request, cancellationToken])!;
    }

    private async Task<TResponse> SendCore<TRequest, TResponse>(
        TRequest request,
        CancellationToken cancellationToken)
        where TRequest : IRequest<TResponse>
    {
        var handler = _provider.GetRequiredService<IRequestHandler<TRequest, TResponse>>();
        var behaviors = _provider.GetServices<IPipelineBehavior<TRequest, TResponse>>().ToArray();

        RequestHandlerDelegate<TResponse> pipeline = () => handler.Handle(request, cancellationToken);
        for (var i = behaviors.Length - 1; i >= 0; i--)
        {
            var behavior = behaviors[i];
            var next = pipeline;
            pipeline = () => behavior.Handle(request, next, cancellationToken);
        }

        return await pipeline();
    }
}
