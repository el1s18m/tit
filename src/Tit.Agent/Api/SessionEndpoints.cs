using System.Security.Claims;
using Tit.Agent.Api;
using Tit.Agent.Llm;
using Tit.Agent.Sessions;

namespace Tit.Agent.Api;

/// <summary>Per-session REST surface. There is deliberately no sign/confirm route here.</summary>
public static class SessionEndpoints
{
    public static IEndpointRouteBuilder MapSessionEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/agent/v1/sessions").RequireAuthorization();

        group.MapPost("/", CreateAsync);
        group.MapPost("/{id}/messages", MessageAsync);
        group.MapGet("/{id}/trace", TraceAsync);
        group.MapGet("/{id}/explain", ExplainAsync);

        return app;
    }

    private static IResult CreateAsync(ClaimsPrincipal user, SessionStore sessions)
    {
        var clientId = ResolveClientId(user);
        if (clientId is null)
            return Results.Json(new { error = "В токене нет валидного client_id/sub." }, statusCode: 401);

        var session = sessions.Create(clientId.Value);
        return Results.Ok(new SessionCreateResponse(
            session.Id, session.ClientId, session.CreatedAt.AddHours(8)));
    }

    private static async Task<IResult> MessageAsync(
        string id,
        MessageRequest request,
        ClaimsPrincipal user,
        SessionStore sessions,
        ToolLoop loop,
        HttpContext http,
        CancellationToken ct)
    {
        var clientId = ResolveClientId(user);
        if (clientId is null)
            return Results.Json(new { error = "В токене нет валидного client_id/sub." }, statusCode: 401);

        var session = sessions.GetOrCreate(id, clientId.Value);
        if (session.ClientId != clientId.Value)
            return Results.NotFound();

        if (string.IsNullOrWhiteSpace(request.Text))
            return Results.BadRequest(new { error = "Пустой текст сообщения." });

        session.AccessToken = http.Request.Headers.Authorization.ToString()
            .Replace("Bearer ", "", StringComparison.Ordinal);

        var result = await loop.RunAsync(session, request.Text, ct);
        return Results.Ok(new MessageResponse(session.Id, result.Blocks, session.State));
    }

    private static IResult TraceAsync(
        string id, ClaimsPrincipal user, SessionStore sessions)
    {
        var clientId = ResolveClientId(user);
        if (clientId is null)
            return Results.Json(new { error = "В токене нет валидного client_id/sub." }, statusCode: 401);

        var session = sessions.Get(id);
        if (session is null || session.ClientId != clientId.Value)
            return Results.NotFound();

        return Results.Ok(new TraceResponse(session.Trace));
    }

    /// <summary>
    /// "Почему так?" for the current scenario: steps, facts with their source call,
    /// calculations, assumptions, gaps with their effect, and the confirmation record.
    /// </summary>
    private static async Task<IResult> ExplainAsync(
        string id, ClaimsPrincipal user, SessionStore sessions, ToolLoop loop, HttpContext http,
        CancellationToken ct)
    {
        var clientId = ResolveClientId(user);
        if (clientId is null)
            return Results.Json(new { error = "В токене нет валидного client_id/sub." }, statusCode: 401);

        var session = sessions.Get(id);
        if (session is null || session.ClientId != clientId.Value)
            return Results.NotFound();

        session.AccessToken = http.Request.Headers.Authorization.ToString()
            .Replace("Bearer ", "", StringComparison.Ordinal);

        var explanation = await loop.ExplainAsync(session, ct);
        return Results.Ok(new ExplainResponse(session.Id, explanation));
    }

    private static long? ResolveClientId(ClaimsPrincipal user)
    {
        var raw = user.FindFirst("client_id")?.Value ?? user.FindFirst("sub")?.Value;
        return long.TryParse(raw, out var value) && value > 0 ? value : null;
    }
}
