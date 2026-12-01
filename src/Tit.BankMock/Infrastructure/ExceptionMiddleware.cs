using System.Text.Json;
using Tit.BankMock.Contracts;
using Tit.BankMock.Domain;

namespace Tit.BankMock.Infrastructure;

/// <summary>
/// Превращает исключения в конверт ErrorDto. Никаких стектрейсов наружу.
/// </summary>
public sealed class ExceptionMiddleware(RequestDelegate next, ILogger<ExceptionMiddleware> logger)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (BankApiException ex)
        {
            await WriteAsync(context, ex.Status, ex.Message);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unhandled error on {Path}", context.Request.Path);
            await WriteAsync(context, 500, "Внутренняя ошибка сервиса. Попробуйте позже.");
        }
    }

    private static async Task WriteAsync(HttpContext context, int status, string message)
    {
        if (context.Response.HasStarted)
            return;

        context.Response.Clear();
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json; charset=utf-8";

        var error = ErrorDto.From(status, message, context.Request.Path);
        await context.Response.WriteAsync(JsonSerializer.Serialize(error, Json));
    }
}
