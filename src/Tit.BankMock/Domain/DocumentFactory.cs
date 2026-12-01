using System.Globalization;
using Tit.BankMock.Data.Entities;
using Tit.BankMock.Domain;

namespace Tit.BankMock.Domain;

public static class DocumentFactory
{
    public static DocumentEntity Create(long clientId, long documentId, long customerCreatorId, long? postClientCreatorId)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);

        var document = new DocumentEntity
        {
            Id = documentId,
            ClientId = clientId,
            DocType = "PAYDOCBY",
            ServiceType = "MOBILE_CLIENT",
            IsFavorite = false,
            CustomerCreatorId = customerCreatorId,
            PostClientCreatorId = postClientCreatorId,
            StatusId = StatusCatalog.Draft,
            DocDate = today
        };

        document.Attributes.AddRange(new (string Name, string? Value)[]
        {
            ("PAYMENT_TYPE", "1"),
            ("PAYMENT_URGENCY", "21"),
            ("CHARGES_TYPE", "1"),
            ("COMMON_COLUMNS_DOC_DATE", today.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)),
            ("COMMON_COLUMNS_CUSTOMER_CURRENCY_CODE", "933"),
            ("COMMON_COLUMNS_CONTRAGENT_BANK_COUNTRY_CODE", "112")
        }.Select(a => new DocumentAttributeEntity { EnumName = a.Name, Value = a.Value }));

        return document;
    }
}

/// <summary>
/// Обязательные реквизиты, после заполнения которых черновик становится
/// «Готов к подписанию». Набор зафиксирован в README §6.2.
/// </summary>
public static class DocumentCompleteness
{
    public static readonly string[] Required =
    [
        "COMMON_COLUMNS_DOC_DATE",
        "COMMON_COLUMNS_DOC_NUMBER",
        "COMMON_COLUMNS_CUSTOMER_ACCOUNT",
        "COMMON_COLUMNS_AMOUNT",
        "PAYMENT_PURPOSE",
        "COMMON_COLUMNS_CONTRAGENT",
        "COMMON_COLUMNS_CONTRAGENT_IDENTIFICATION_NUMBER",
        "COMMON_COLUMNS_CONTRAGENT_ACCOUNT",
        "COMMON_COLUMNS_CONTRAGENT_BANK_BIC"
    ];

    public static bool IsReady(IReadOnlyDictionary<string, string?> attributes) =>
        Required.All(name =>
            attributes.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value));

    public static void ApplyStatus(DocumentEntity document)
    {
        var attributes = document.Attributes
            .ToDictionary(a => a.EnumName, a => a.Value, StringComparer.Ordinal);

        document.StatusId = IsReady(attributes)
            ? StatusCatalog.ReadyToSign
            : StatusCatalog.Draft;
    }
}
