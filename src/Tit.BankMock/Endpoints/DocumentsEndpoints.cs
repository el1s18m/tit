using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Tit.Bank.Contracts;
using Tit.BankMock.Data;
using Tit.BankMock.Data.Entities;
using Tit.BankMock.Domain;
using Tit.BankMock.Infrastructure;

namespace Tit.BankMock.Endpoints;

public static class DocumentsEndpoints
{
    private static readonly JsonSerializerOptions Json = ExceptionMiddleware.Json;

    private static readonly HashSet<string> AllowedAttributes = new(StringComparer.Ordinal)
    {
        "PAYMENT_TYPE", "PAYMENT_URGENCY", "CHARGES_TYPE",
        "COMMON_COLUMNS_DOC_DATE", "COMMON_COLUMNS_DOC_NUMBER", "COMMON_COLUMNS_DOC_REFERENCE",
        "COMMON_COLUMNS_CUSTOMER_UNP", "COMMON_COLUMNS_CUSTOMER_ACCOUNT",
        "COMMON_COLUMNS_CUSTOMER_CURRENCY_CODE", "COMMON_COLUMNS_AMOUNT", "PAYMENT_PURPOSE",
        "COMMON_COLUMNS_CONTRAGENT", "COMMON_COLUMNS_CONTRAGENT_IDENTIFICATION_NUMBER",
        "COMMON_COLUMNS_CONTRAGENT_ACCOUNT", "CONTRAGENT_BANK_NAME",
        "COMMON_COLUMNS_CONTRAGENT_BANK_BIC", "COMMON_COLUMNS_CONTRAGENT_BANK_COUNTRY_CODE",
        "COMMON_COLUMNS_DATE_RECEIVED", "COMMON_COLUMNS_DATE_EXECUTION"
    };

    private static readonly HashSet<string> ServiceTypes = new(StringComparer.Ordinal)
    {
        "MOBILE_CLIENT", "INTERNET_CLIENT"
    };

    public static IEndpointRouteBuilder MapDocumentsEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1").RequireAuthorization();

        api.MapGet("/clients/{id:long}/documents", GetDocumentsAsync);
        api.MapPost("/clients/{id:long}/documents", CreateDocumentAsync);
        api.MapPatch("/clients/{id:long}/documents/{documentId:long}", PatchDocumentAsync);
        api.MapPost("/clients/{id:long}/documents/{documentId:long}/sign", SignDocumentAsync);

        return app;
    }

    private static async Task<IResult> SignDocumentAsync(
        long id,
        long documentId,
        SignDocumentRequest? request,
        [FromHeader(Name = "X-Idempotency-Key")] string? idempotencyKey,
        ClaimsPrincipal user,
        BankDbContext db,
        IdempotencyService idempotency,
        CancellationToken ct)
    {
        var clientExists = await db.Clients.AnyAsync(c => c.Id == id, ct);
        if (!clientExists)
            throw new BankApiException(404, $"Клиент с id={id} не найден в системе");

        user.EnsureOwnClient(id);

        if (request is null)
            throw new BankApiException(400, "Тело запроса обязательно");

        if (string.IsNullOrWhiteSpace(idempotencyKey))
            throw new BankApiException(400, "Заголовок X-Idempotency-Key обязателен");

        if (request.SignerId is null or <= 0)
            throw new BankApiException(400, "signerId обязателен");

        var subject = long.TryParse(user.FindFirst("sub")?.Value, out var sub) ? sub : (long?)null;
        if (subject != request.SignerId)
            throw new BankApiException(403,
                $"У пользователя signerId={request.SignerId} нет права подписи");

        if (request.SignType is not ("GOS_ECP" or "OTP_SMS" or "MOBILE_ECP"))
            throw new BankApiException(400, "signType должен быть GOS_ECP, OTP_SMS или MOBILE_ECP");

        if (string.IsNullOrWhiteSpace(request.Signature))
            throw new BankApiException(400, "signature обязателен");

        if (!Convert.TryFromBase64String(request.Signature, new byte[request.Signature.Length], out _))
            throw new BankApiException(422,
                "Ошибка проверки ЭЦП: подпись не является корректной Base64-строкой");

        var document = await db.Documents
            .Include(d => d.Attributes)
            .FirstOrDefaultAsync(d => d.Id == documentId && d.ClientId == id, ct);

        if (document is null)
            throw new BankApiException(404, $"Документ id={documentId} не найден у клиента {id}");

        var requestHash = IdempotencyService.Hash(
            $"{documentId}|{request.SignerId}|{request.SignType}|{request.Signature}");

        var stored = await idempotency.FindAsync(idempotencyKey, requestHash, ct);
        if (stored is not null)
            return Results.Content(stored.Body, "application/json; charset=utf-8", statusCode: stored.StatusCode);

        if (document.StatusId != StatusCatalog.ReadyToSign)
            throw new BankApiException(409,
                $"Документ id={documentId} нельзя подписать: текущий статус '{StatusCatalog.Name(document.StatusId)}' ({document.StatusId})");

        document.StatusId = StatusCatalog.Accepted;
        document.PostClientCreatorId ??= request.PostClientSignerId;

        var received = DateTime.UtcNow.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture);
        var receivedAttribute = document.Attributes
            .FirstOrDefault(a => a.EnumName == "COMMON_COLUMNS_DATE_RECEIVED");

        if (receivedAttribute is null)
            document.Attributes.Add(new DocumentAttributeEntity
            {
                EnumName = "COMMON_COLUMNS_DATE_RECEIVED",
                Value = received
            });
        else
            receivedAttribute.Value = received;

        await db.SaveChangesAsync(ct);

        var body = JsonSerializer.Serialize(ToDto(document), Json);
        await idempotency.SaveAsync(idempotencyKey, requestHash, 200, body, ct);

        return Results.Content(body, "application/json; charset=utf-8", statusCode: 200);
    }

    private static async Task<IResult> CreateDocumentAsync(
        long id,
        CreateDocumentRequest? request,
        [FromHeader(Name = "X-Idempotency-Key")] string? idempotencyKey,
        ClaimsPrincipal user,
        BankDbContext db,
        IdempotencyService idempotency,
        CancellationToken ct)
    {
        var exists = await db.Clients.AnyAsync(c => c.Id == id, ct);
        if (!exists)
            throw new BankApiException(404, $"Клиент с id={id} не найден в системе");

        user.EnsureOwnClient(id);

        if (request is null)
            throw new BankApiException(400, "Тело запроса обязательно");

        if (string.IsNullOrWhiteSpace(idempotencyKey))
            throw new BankApiException(400, "Заголовок X-Idempotency-Key обязателен");

        if (!string.Equals(request.DocType, "PAYDOCBY", StringComparison.Ordinal))
            throw new BankApiException(400, "Поддерживается только docType=PAYDOCBY");

        if (request.ServiceType is null || !ServiceTypes.Contains(request.ServiceType))
            throw new BankApiException(400, "serviceType должен быть MOBILE_CLIENT или INTERNET_CLIENT");

        if (request.CustomerCreatorId is null or <= 0)
            throw new BankApiException(400, "customerCreatorId обязателен");

        var subject = long.TryParse(user.FindFirst("sub")?.Value, out var sub) ? sub : (long?)null;
        if (subject != request.CustomerCreatorId)
            throw new BankApiException(403,
                $"У пользователя customerCreatorId={request.CustomerCreatorId} нет прав на создание документов");

        var attributes = request.Attributes;
        var requestPayload = $"{id}|PAYDOCBY|{request.ServiceType}|{request.CustomerCreatorId}";
        if (attributes is { Count: > 0 })
            requestPayload += "|" + JsonSerializer.Serialize(
                attributes.OrderBy(a => a?.EnumName, StringComparer.Ordinal), Json);
        var requestHash = IdempotencyService.Hash(requestPayload);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var stored = await idempotency.FindAsync(idempotencyKey, requestHash, ct);
        if (stored is not null)
        {
            var replay = JsonSerializer.Deserialize<JsonElement>(stored.Body, Json);
            var replayId = replay.GetProperty("id").GetInt64();
            return Results.Created($"/api/v1/clients/{id}/documents/{replayId}", replay);
        }

        var nextId = (await db.Documents.MaxAsync(d => (long?)d.Id, ct) ?? 20095191) + 1;
        var postId = long.TryParse(user.FindFirst("post_id")?.Value, out var p) ? p : (long?)null;

        var document = DocumentFactory.Create(id, nextId, request.CustomerCreatorId.Value, postId);
        if (attributes is { Count: > 0 })
            ApplyAttributes(document, attributes);
        db.Documents.Add(document);
        await db.SaveChangesAsync(ct);

        var body = JsonSerializer.Serialize(new { id = nextId }, Json);
        await idempotency.SaveAsync(idempotencyKey, requestHash, 201, body, ct);
        await transaction.CommitAsync(ct);

        return Results.Created($"/api/v1/clients/{id}/documents/{nextId}", new { id = nextId });
    }

    private static async Task<IResult> PatchDocumentAsync(
        long id,
        long documentId,
        PatchDocumentRequest? request,
        ClaimsPrincipal user,
        BankDbContext db,
        CancellationToken ct)
    {
        var clientExists = await db.Clients.AnyAsync(c => c.Id == id, ct);
        if (!clientExists)
            throw new BankApiException(404, $"Клиент с id={id} не найден в системе");

        user.EnsureOwnClient(id);

        var document = await db.Documents
            .Include(d => d.Attributes)
            .FirstOrDefaultAsync(d => d.Id == documentId && d.ClientId == id, ct);

        if (document is null)
            throw new BankApiException(404, $"Документ id={documentId} не найден у клиента {id}");

        if (request is null)
            throw new BankApiException(400, "Тело запроса обязательно");

        var incoming = request.Attributes;

        if (incoming is null && request.IsFavorite is null)
            throw new BankApiException(400, "Передайте attributes и/или isFavorite");

        // Attributes are a document edit and are only allowed while the document is
        // editable. A favorite mark is UI metadata, so it may be toggled at any status.
        if (incoming is { Count: > 0 })
        {
            if (!StatusCatalog.IsEditable(document.StatusId))
                throw new BankApiException(409,
                    $"Редактирование запрещено: документ id={documentId} находится в статусе '{StatusCatalog.Name(document.StatusId)}' ({document.StatusId})");

            ApplyAttributes(document, incoming);
        }
        else if (incoming is { Count: 0 } && request.IsFavorite is null)
        {
            throw new BankApiException(400, "Передайте хотя бы один атрибут");
        }

        if (request.IsFavorite is not null)
            document.IsFavorite = request.IsFavorite.Value;

        await db.SaveChangesAsync(ct);

        return Results.Ok(ToDto(document));
    }

    private static void ApplyAttributes(DocumentEntity document, List<AttributeInput> incoming)
    {
        if (incoming.Any(a => string.IsNullOrWhiteSpace(a?.EnumName)))
            throw new BankApiException(400, "У каждого атрибута должен быть enumName");

        var duplicate = incoming
            .GroupBy(a => a.EnumName!, StringComparer.Ordinal)
            .FirstOrDefault(g => g.Count() > 1);

        if (duplicate is not null)
            throw new BankApiException(400, $"Атрибут {duplicate.Key} передан более одного раза");

        var unknown = incoming.FirstOrDefault(a => !AllowedAttributes.Contains(a.EnumName!));
        if (unknown is not null)
            throw new BankApiException(400, $"Неизвестный или read-only атрибут {unknown.EnumName}");

        foreach (var attribute in incoming)
            ValidateValue(attribute.EnumName!, attribute.Value);

        foreach (var attribute in incoming)
        {
            var value = string.IsNullOrEmpty(attribute.Value) ? null : attribute.Value;
            var existing = document.Attributes.FirstOrDefault(a => a.EnumName == attribute.EnumName);
            if (existing is null)
                document.Attributes.Add(new DocumentAttributeEntity { EnumName = attribute.EnumName!, Value = value });
            else
                existing.Value = value;
        }

        DocumentCompleteness.ApplyStatus(document);
    }

    private static void ValidateValue(string enumName, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;

        switch (enumName)
        {
            case "COMMON_COLUMNS_AMOUNT":
                if (!decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount)
                    || amount <= 0)
                    throw new BankApiException(422, "Сумма должна быть положительным числом");

                if (decimal.Round(amount, 2) != amount)
                    throw new BankApiException(422, "Сумма должна содержать не более двух знаков после запятой");
                break;

            case "COMMON_COLUMNS_CUSTOMER_ACCOUNT":
            case "COMMON_COLUMNS_CONTRAGENT_ACCOUNT":
                if (!IbanValidator.HasValidShape(value))
                    throw new BankApiException(422, $"{enumName}: некорректный формат IBAN");
                break;

            case "COMMON_COLUMNS_DOC_DATE":
                if (!DateOnly.TryParseExact(value, "dd.MM.yyyy", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out _))
                    throw new BankApiException(422, "COMMON_COLUMNS_DOC_DATE: ожидается DD.MM.YYYY");
                break;
        }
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
