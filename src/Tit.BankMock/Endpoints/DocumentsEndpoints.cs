using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Tit.BankMock.Contracts;
using Tit.BankMock.Data;
using Tit.BankMock.Data.Entities;
using Tit.BankMock.Domain;
using Tit.BankMock.Infrastructure;

namespace Tit.BankMock.Endpoints;

public static class DocumentsEndpoints
{
    public static IEndpointRouteBuilder MapDocumentsEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1").RequireAuthorization();

        api.MapGet("/clients/{id:long}/documents", GetDocumentsAsync);

        return app;
    }

    private static async Task<IResult> GetDocumentsAsync(
        long id,
        string? docType,
        int? statusId,
        string? dateFrom,
        string? dateTo,
        bool? isFavorite,
        int? limit,
        int? offset,
        ClaimsPrincipal user,
        BankDbContext db,
        CancellationToken ct)
    {
        var from = ParseDate(dateFrom, "dateFrom");
        var to = ParseDate(dateTo, "dateTo");

        var exists = await db.Clients.AnyAsync(c => c.Id == id, ct);
        if (!exists)
            throw new BankApiException(404, $"Клиент с id={id} не найден в системе");

        user.EnsureOwnClient(id);

        var query = db.Documents
            .AsNoTracking()
            .Include(d => d.Attributes)
            .Where(d => d.ClientId == id);

        if (!string.IsNullOrWhiteSpace(docType))
            query = query.Where(d => d.DocType == docType);

        if (statusId is not null)
            query = query.Where(d => d.StatusId == statusId);

        if (from is not null)
            query = query.Where(d => d.DocDate >= from);

        if (to is not null)
            query = query.Where(d => d.DocDate <= to);

        if (isFavorite is not null)
            query = query.Where(d => d.IsFavorite == isFavorite);

        var take = Math.Clamp(limit ?? 20, 1, 100);
        var skip = Math.Max(offset ?? 0, 0);

        var documents = await query
            .OrderBy(d => d.Id)
            .Skip(skip)
            .Take(take)
            .ToListAsync(ct);

        return Results.Ok(documents.Select(ToDto).ToArray());
    }

    internal static DocumentDto ToDto(DocumentEntity document)
    {
        var status = new StatusDto(
            document.StatusId,
            StatusCatalog.Name(document.StatusId),
            null,
            StatusCatalog.Visuals[document.StatusId].Icon,
            StatusCatalog.Visuals[document.StatusId].Color);

        return new DocumentDto(
            document.Id,
            document.DocType,
            document.Attributes
                .OrderBy(a => a.Id)
                .Select(a => new AttributeDto(a.EnumName, a.Value))
                .ToArray(),
            status,
            document.CustomerCreatorId,
            document.PostClientCreatorId,
            document.ServiceType,
            document.IsFavorite);
    }

    private static DateOnly? ParseDate(string? value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        if (DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var date))
            return date;

        throw new BankApiException(400,
            $"Некорректный формат параметра {parameterName}. Ожидается YYYY-MM-DD");
    }
}
