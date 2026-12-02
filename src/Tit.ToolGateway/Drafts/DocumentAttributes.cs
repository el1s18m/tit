using System.Globalization;

namespace Tit.ToolGateway.Drafts;

/// <summary>
/// Maps the free-form attribute names a model naturally writes ("amount", "получатель")
/// to the canonical enum names the bank accepts. Unknown names and conflicting aliases
/// fail before anything is sent to the bank, with a message that lists what is allowed.
/// </summary>
public static class DocumentAttributes
{
    internal const string InvalidAmountMessage = "Сумма должна быть положительным числом.";

    public const string Amount = "COMMON_COLUMNS_AMOUNT";
    public const string Purpose = "PAYMENT_PURPOSE";
    public const string Recipient = "COMMON_COLUMNS_CONTRAGENT";
    public const string Currency = "COMMON_COLUMNS_CUSTOMER_CURRENCY_CODE";
    public const string DebitAccount = "COMMON_COLUMNS_CUSTOMER_ACCOUNT";

    /// <summary>Every attribute the bank mock accepts (see <c>DocumentsEndpoints.AllowedAttributes</c>).</summary>
    public static readonly HashSet<string> Canonical = new(StringComparer.Ordinal)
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

    public static readonly IReadOnlyDictionary<string, string> Aliases =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["amount"] = Amount,
            ["sum"] = Amount,
            ["сумма"] = Amount,
            ["currency"] = Currency,
            ["валюта"] = Currency,
            ["purpose"] = Purpose,
            ["paymentPurpose"] = Purpose,
            ["назначение"] = Purpose,
            ["recipient"] = Recipient,
            ["counterparty"] = Recipient,
            ["counterpartyName"] = Recipient,
            ["payee"] = Recipient,
            ["получатель"] = Recipient,
            ["unp"] = "COMMON_COLUMNS_CONTRAGENT_IDENTIFICATION_NUMBER",
            ["counterpartyUnp"] = "COMMON_COLUMNS_CONTRAGENT_IDENTIFICATION_NUMBER",
            ["recipientUnp"] = "COMMON_COLUMNS_CONTRAGENT_IDENTIFICATION_NUMBER",
            ["creditAccount"] = "COMMON_COLUMNS_CONTRAGENT_ACCOUNT",
            ["counterpartyAccount"] = "COMMON_COLUMNS_CONTRAGENT_ACCOUNT",
            ["recipientAccount"] = "COMMON_COLUMNS_CONTRAGENT_ACCOUNT",
            ["payeeAccount"] = "COMMON_COLUMNS_CONTRAGENT_ACCOUNT",
            ["toAccount"] = "COMMON_COLUMNS_CONTRAGENT_ACCOUNT",
            ["bic"] = "COMMON_COLUMNS_CONTRAGENT_BANK_BIC",
            ["recipientBic"] = "COMMON_COLUMNS_CONTRAGENT_BANK_BIC",
            ["bank"] = "CONTRAGENT_BANK_NAME",
            ["recipientBank"] = "CONTRAGENT_BANK_NAME",
            ["country"] = "COMMON_COLUMNS_CONTRAGENT_BANK_COUNTRY_CODE",
            ["debitAccount"] = DebitAccount,
            ["fromAccount"] = DebitAccount,
            ["payerAccount"] = DebitAccount,
            ["payerUnp"] = "COMMON_COLUMNS_CUSTOMER_UNP",
            ["docDate"] = "COMMON_COLUMNS_DOC_DATE",
            ["date"] = "COMMON_COLUMNS_DOC_DATE",
            ["docNumber"] = "COMMON_COLUMNS_DOC_NUMBER",
            ["number"] = "COMMON_COLUMNS_DOC_NUMBER",
            ["paymentType"] = "PAYMENT_TYPE",
            ["urgency"] = "PAYMENT_URGENCY",
            ["chargesType"] = "CHARGES_TYPE"
        };

    internal static bool IsAmount(string key)
    {
        key = key.Trim();
        return key == Amount || Aliases.GetValueOrDefault(key) == Amount;
    }

    public static bool TryNormalize(
        IReadOnlyDictionary<string, string?> input,
        out Dictionary<string, string?> normalized,
        out string? error)
    {
        normalized = new Dictionary<string, string?>(StringComparer.Ordinal);
        error = null;

        foreach (var (rawKey, value) in input)
        {
            var key = rawKey.Trim();
            string target;

            if (Canonical.Contains(key))
            {
                target = key;
            }
            else if (!Aliases.TryGetValue(key, out target!))
            {
                error = $"Неизвестный реквизит «{key}». Допустимые: {string.Join(", ", Canonical.Order())}.";
                normalized = [];
                return false;
            }

            if (normalized.TryGetValue(target, out var existing)
                && !string.Equals(existing, value, StringComparison.Ordinal))
            {
                error = $"Реквизит «{target}» передан дважды.";
                normalized = [];
                return false;
            }

            normalized[target] = value;
        }

        if (normalized.Count == 0)
        {
            error = "Нужен хотя бы один реквизит платежа.";
            return false;
        }

        if (normalized.TryGetValue(Amount, out var amountText))
        {
            if (!decimal.TryParse(amountText, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount)
                || amount <= 0)
            {
                error = InvalidAmountMessage;
                normalized = [];
                return false;
            }

            normalized[Amount] = amount.ToString("F2", CultureInfo.InvariantCulture);
        }

        return true;
    }
}
