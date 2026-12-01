using System.Text.Json;
using Tit.BankMock.Contracts;

namespace Tit.BankMock.Infrastructure;

/// <summary>
/// X-Mock-Fault: 500 | timeout | empty. Действует только на /api/v1,
/// чтобы не ломать health и служебные маршруты.
/// </summary>
public sealed class FaultMiddleware(RequestDelegate next)
{
    private static readonly JsonSerializerOptions Json = ExceptionMiddleware.Json;

    public async Task InvokeAsync(HttpContext context, FaultInjector injector)
    {
        if (!context.Request.Path.StartsWithSegments("/api/v1"))
        {
            await next(context);
            return;
        }

        var header = context.Request.Headers["X-Mock-Fault"].ToString();
        var mode = string.IsNullOrWhiteSpace(header) ? injector.TakeNext() : header;

        switch (mode)
        {
            case "500":
                await WriteAsync(context, 500, "Имитация внутренней ошибки банковского сервиса");
                return;

            case "timeout":
                await Task.Delay(TimeSpan.FromSeconds(2), context.RequestAborted);
                await WriteAsync(context, 504, "Банковский сервис не ответил вовремя");
                return;

            case "empty" when HttpMethods.IsGet(context.Request.Method):
                context.Response.StatusCode = StatusCodes.Status200OK;
                context.Response.ContentType = "application/json; charset=utf-8";
                await context.Response.WriteAsync("[]");
                return;
        }

        await next(context);
    }

    private static async Task WriteAsync(HttpContext context, int status, string message)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/json; charset=utf-8";
        var error = ErrorDto.From(status, message, context.Request.Path);
        await context.Response.WriteAsync(JsonSerializer.Serialize(error, Json));
    }
}
