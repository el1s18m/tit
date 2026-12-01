namespace Tit.BankMock.Infrastructure;

/// <summary>
/// Сквозной X-Request-ID: принимаем клиентский или генерируем свой и всегда возвращаем.
/// </summary>
public sealed class RequestIdMiddleware(RequestDelegate next)
{
    public const string ItemKey = "requestId";

    public async Task InvokeAsync(HttpContext context)
    {
        var incoming = context.Request.Headers["X-Request-ID"].ToString();
        var requestId = string.IsNullOrWhiteSpace(incoming) ? Guid.NewGuid().ToString() : incoming;

        context.Items[ItemKey] = requestId;
        context.Response.Headers["X-Request-ID"] = requestId;

        await next(context);
    }

    public static string Get(HttpContext context) =>
        context.Items[ItemKey]?.ToString() ?? "";
}
