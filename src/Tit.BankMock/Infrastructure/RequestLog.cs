using System.Diagnostics;
using System.Text.Json;

namespace Tit.BankMock.Infrastructure;

/// <summary>
/// Пишет JSONL-лог банковских вызовов: request_id, метод, путь, статус, длительность.
/// </summary>
public sealed class RequestLog(RequestLogWriter writer) : IMiddleware
{
    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        if (!context.Request.Path.StartsWithSegments("/api/v1"))
        {
            await next(context);
            return;
        }

        var stopwatch = Stopwatch.StartNew();
        try
        {
            await next(context);
        }
        finally
        {
            stopwatch.Stop();
            writer.Write(new
            {
                ts = DateTimeOffset.UtcNow,
                requestId = RequestIdMiddleware.Get(context),
                method = context.Request.Method,
                path = context.Request.Path.Value,
                status = context.Response.StatusCode,
                durationMs = stopwatch.ElapsedMilliseconds,
                clientId = context.User?.FindFirst("client_id")?.Value
            });
        }
    }
}

public sealed class RequestLogWriter(IConfiguration configuration)
{
    private readonly Lock _gate = new();

    private string Path => configuration["Logging:RequestLogPath"] ?? "logs/bank-requests.jsonl";

    public void Write(object entry)
    {
        var line = JsonSerializer.Serialize(entry);
        lock (_gate)
        {
            var file = System.IO.Path.GetFullPath(Path);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            File.AppendAllText(file, line + Environment.NewLine);
        }
    }
}
