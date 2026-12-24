using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SmartOB.SharedKernel.Common.Results;

namespace SmartOB.SharedKernel.Http;

public static class ResultHttpExtensions
{
    public static IResult ToHttp(this Result result, int successStatusCode = StatusCodes.Status204NoContent)
    {
        if (result.IsSuccess)
        {
            return successStatusCode == StatusCodes.Status204NoContent
                ? Results.NoContent()
                : Results.StatusCode(successStatusCode);
        }

        return ToProblem(result);
    }

    public static IResult ToHttp<T>(
        this Result<T> result,
        int successStatusCode = StatusCodes.Status200OK,
        Func<T, string>? createdLocation = null)
    {
        if (result.IsSuccess)
        {
            if (successStatusCode == StatusCodes.Status201Created && createdLocation is not null && result.Value is not null)
            {
                return Results.Created(createdLocation(result.Value), result.Value);
            }

            return successStatusCode switch
            {
                StatusCodes.Status201Created => Results.Created(string.Empty, result.Value),
                StatusCodes.Status204NoContent => Results.NoContent(),
                _ => Results.Ok(result.Value),
            };
        }

        return ToProblem(result);
    }

    private static IResult ToProblem(Result result)
    {
        var primaryCode = result.Errors.FirstOrDefault()?.Code ?? "bad_request";
        var (status, title) = primaryCode switch
        {
            "not_found" => (StatusCodes.Status404NotFound, "Resource not found"),
            "forbidden" => (StatusCodes.Status403Forbidden, "Forbidden"),
            "unauthorized" or "invalid_credentials" => (StatusCodes.Status401Unauthorized, "Unauthorized"),
            "conflict" => (StatusCodes.Status409Conflict, "Conflict"),
            "rate_limited" => (StatusCodes.Status429TooManyRequests, "Too many requests"),
            "service_unavailable" => (StatusCodes.Status503ServiceUnavailable, "Service unavailable"),
            _ => (StatusCodes.Status400BadRequest, "Request validation failed"),
        };

        var detail = result.Errors.FirstOrDefault()?.Message ?? title;
        var problem = new ProblemDetails
        {
            Status = status,
            Title = title,
            Detail = detail,
            Type = $"https://httpstatuses.com/{status}",
        };
        problem.Extensions["errors"] = result.Errors.ToArray();

        return Results.Problem(problem);
    }
}
