using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Tit.ToolGateway.Drafts;

namespace Tit.ToolGateway.Confirmations;

/// <summary>
/// Hash of the requisites that must not change between issuing and approving a token.
/// Covers client, debit account, payee, payee account, UNP, amount, currency, purpose and doc type.
/// </summary>
public static class CanonicalDraft
{
    private const string DocType = "PAYDOCBY";

    public static string Hash(DraftSnapshot draft)
    {
        var canonical = string.Join('|',
            draft.ClientId.ToString(CultureInfo.InvariantCulture),
            Attribute(draft, "COMMON_COLUMNS_CUSTOMER_ACCOUNT"),
            Attribute(draft, "COMMON_COLUMNS_CONTRAGENT_ACCOUNT"),
            Attribute(draft, "COMMON_COLUMNS_CONTRAGENT_IDENTIFICATION_NUMBER"),
            Attribute(draft, "COMMON_COLUMNS_AMOUNT"),
            Attribute(draft, "COMMON_COLUMNS_CUSTOMER_CURRENCY_CODE"),
            Attribute(draft, "PAYMENT_PURPOSE"),
            DocType);

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }

    private static string Attribute(DraftSnapshot draft, string name) =>
        draft.Attributes.TryGetValue(name, out var value) ? value ?? "" : "";
}
