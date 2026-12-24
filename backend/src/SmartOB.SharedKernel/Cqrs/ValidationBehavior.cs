using System.Reflection;
using FluentValidation;
using SmartOB.SharedKernel.Common.Results;

namespace SmartOB.SharedKernel.Cqrs;

public sealed class ValidationBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    private readonly IEnumerable<IValidator<TRequest>> _validators;

    public ValidationBehavior(IEnumerable<IValidator<TRequest>> validators) => _validators = validators;

    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        if (!_validators.Any())
        {
            return await next();
        }

        var context = new ValidationContext<TRequest>(request);
        var results = await Task.WhenAll(_validators.Select(v => v.ValidateAsync(context, cancellationToken)));
        var failures = results
            .SelectMany(r => r.Errors)
            .Where(f => f is not null)
            .Select(f => new ResultError(
                string.IsNullOrWhiteSpace(f.ErrorCode) ? "validation_error" : f.ErrorCode,
                f.ErrorMessage))
            .ToArray();

        if (failures.Length == 0)
        {
            return await next();
        }

        return CreateFailureResponse(failures);
    }

    private static TResponse CreateFailureResponse(ResultError[] errors)
    {
        var responseType = typeof(TResponse);
        if (responseType == typeof(Result))
        {
            return (TResponse)(object)Result.Failure(errors);
        }

        if (responseType.IsGenericType && responseType.GetGenericTypeDefinition() == typeof(Result<>))
        {
            var valueType = responseType.GetGenericArguments()[0];
            var failureMethod = typeof(Result)
                .GetMethods(BindingFlags.Public | BindingFlags.Static)
                .First(m => m.Name == nameof(Result.Failure) && m.IsGenericMethod && m.GetParameters().Length == 1)
                .MakeGenericMethod(valueType);
            return (TResponse)failureMethod.Invoke(null, [errors])!;
        }

        throw new ValidationException(errors.Select(e => new FluentValidation.Results.ValidationFailure(e.Code, e.Message)));
    }
}
