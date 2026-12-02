namespace Tit.ToolGateway.Drafts;

/// <summary>
/// The requisites a person must see before approving a payment, and the fields without
/// which the bank will not accept a draft for signing (same list as the bank's readiness rule).
/// </summary>
public static class DraftRequisites
{
    public static readonly IReadOnlyDictionary<string, string> Required = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["COMMON_COLUMNS_DOC_DATE"] = "дата документа",
        ["COMMON_COLUMNS_DOC_NUMBER"] = "номер документа",
        ["COMMON_COLUMNS_CUSTOMER_ACCOUNT"] = "счёт списания",
        ["COMMON_COLUMNS_AMOUNT"] = "сумма",
        ["PAYMENT_PURPOSE"] = "назначение платежа",
        ["COMMON_COLUMNS_CONTRAGENT"] = "получатель",
        ["COMMON_COLUMNS_CONTRAGENT_IDENTIFICATION_NUMBER"] = "УНП получателя",
        ["COMMON_COLUMNS_CONTRAGENT_ACCOUNT"] = "счёт получателя",
        ["COMMON_COLUMNS_CONTRAGENT_BANK_BIC"] = "БИК банка получателя"
    };

    /// <summary>
    /// Attributes the bank stamps on an accepted or executed document. They describe the
    /// old payment and must never be carried into a new draft.
    /// </summary>
    public static readonly IReadOnlySet<string> SystemOnly = new HashSet<string>(StringComparer.Ordinal)
    {
        "COMMON_COLUMNS_DOC_REFERENCE",
        "COMMON_COLUMNS_DATE_RECEIVED",
        "COMMON_COLUMNS_DATE_EXECUTION",
        "COMMON_COLUMNS_DOC_DATE",
        "COMMON_COLUMNS_DOC_NUMBER"
    };

    public static IReadOnlyList<string> Missing(IReadOnlyDictionary<string, string?> attributes) =>
        Required
            .Where(r => !attributes.TryGetValue(r.Key, out var value) || string.IsNullOrWhiteSpace(value))
            .Select(r => r.Value)
            .ToArray();

    /// <summary>Requisites in the shape written to the audit journal and shown on the confirmation card.</summary>
    public static object Summary(IReadOnlyDictionary<string, string?> a) => new
    {
        amount = Get(a, "COMMON_COLUMNS_AMOUNT"),
        currencyCode = Get(a, "COMMON_COLUMNS_CUSTOMER_CURRENCY_CODE"),
        recipient = Get(a, "COMMON_COLUMNS_CONTRAGENT"),
        recipientUnp = Get(a, "COMMON_COLUMNS_CONTRAGENT_IDENTIFICATION_NUMBER"),
        recipientAccount = Get(a, "COMMON_COLUMNS_CONTRAGENT_ACCOUNT"),
        recipientBank = Get(a, "CONTRAGENT_BANK_NAME"),
        recipientBic = Get(a, "COMMON_COLUMNS_CONTRAGENT_BANK_BIC"),
        purpose = Get(a, "PAYMENT_PURPOSE"),
        debitAccount = Get(a, "COMMON_COLUMNS_CUSTOMER_ACCOUNT"),
        documentNumber = Get(a, "COMMON_COLUMNS_DOC_NUMBER"),
        documentDate = Get(a, "COMMON_COLUMNS_DOC_DATE")
    };

    private static string? Get(IReadOnlyDictionary<string, string?> a, string key) =>
        a.TryGetValue(key, out var value) ? value : null;
}
