using Microsoft.AspNetCore.Diagnostics;

namespace Gander.Api.Infrastructure;

/// <summary>An expected failure whose message is safe to show to the user.</summary>
public class UserFacingException(string message, int status = StatusCodes.Status400BadRequest) : Exception(message)
{
    public int Status => status;

    public static UserFacingException NotFound(string what) =>
        new($"{what} not found.", StatusCodes.Status404NotFound);
}

public class UserFacingExceptionHandler : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        var result = exception switch
        {
            UserFacingException e => Results.Problem(e.Message, statusCode: e.Status),
            BadHttpRequestException e => Results.Problem("The request is not valid.", statusCode: e.StatusCode),
            _ => null,
        };
        if (result is null) return false;
        await result.ExecuteAsync(context);
        return true;
    }
}
