using Microsoft.EntityFrameworkCore;
using Tit.BankMock.Data;
using Tit.BankMock.Domain;
using Tit.BankMock.Infrastructure;

namespace Tit.BankMock.Endpoints;

public static class MockAdminEndpoints
{
    public static IEndpointRouteBuilder MapMockAdminEndpoints(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/_mock");

        admin.MapPost("/faults", (FaultRequest request, FaultInjector injector) =>
        {
            if (!FaultInjector.Modes.Contains(request.Mode))
                throw new BankApiException(400,
                    $"mode должен быть одним из: {string.Join(", ", FaultInjector.Modes)}");

            injector.Set(request.Mode!, request.Count);
            return Results.Ok(injector.Snapshot());
        });

        admin.MapDelete("/faults", (FaultInjector injector) =>
        {
            injector.Clear();
            return Results.NoContent();
        });

        admin.MapGet("/state", async (FaultInjector injector, BankDbContext db, CancellationToken ct) =>
        {
            var byStatus = await db.Documents
                .GroupBy(d => d.StatusId)
                .Select(g => new { statusId = g.Key, count = g.Count() })
                .ToListAsync(ct);

            return Results.Ok(new
            {
                clients = await db.Clients.CountAsync(ct),
                counterparties = await db.Counterparties.CountAsync(ct),
                documents = await db.Documents.CountAsync(ct),
                documentsByStatus = byStatus.ToDictionary(x => StatusCatalog.Name(x.statusId), x => x.count),
                fault = injector.Snapshot()
            });
        });

        return app;
    }

    public sealed record FaultRequest(string? Mode, int Count = 1);
}
