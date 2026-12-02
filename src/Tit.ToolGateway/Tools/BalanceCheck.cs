using System.Globalization;
using Tit.ToolContracts;
using Tit.ToolGateway.Bank;

namespace Tit.ToolGateway.Tools;

/// <summary>
/// Compares a payment with the debit account's balance before the human decides. A warning, never a block:
/// the person sees whether the money is there — also counting other prepared, not yet sent payments
/// from the same account — and decides themselves.
/// </summary>
internal static class BalanceCheck
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static async Task<object> RunAsync(
        IBankApiClient bank, ToolContext ctx, long draftId, IReadOnlyDictionary<string, string?> attributes, CancellationToken ct)
    {
        var account = attributes.GetValueOrDefault("COMMON_COLUMNS_CUSTOMER_ACCOUNT") ?? "";
        DraftMapping.TryParseAmount(attributes.GetValueOrDefault(DraftMapping.AmountAttribute), out var amount);

        decimal balance;
        string currency;
        try
        {
            var dto = await bank.GetBalanceAsync(account, ctx.AccessToken, ct);
            DraftMapping.TryParseAmount(dto.Balance, out balance);
            currency = dto.Currency.AlphaCode;
        }
        catch (BankApiException ex)
        {
            return new
            {
                status = "unavailable",
                account,
                amount = F(amount),
                text = $"Остаток счёта {account} проверить не удалось ({ex.Message}). Убедитесь, что денег хватает, прежде чем подтверждать."
            };
        }

        // Other payments from the same account that are prepared but not sent yet will take money too.
        var others = new List<(long Id, decimal Amount)>();
        var othersKnown = true;
        try
        {
            var documents = await bank.SearchDocumentsAsync(
                ctx.ClientId, new DocumentQuery("PAYDOCBY", null, null, null, 100), ctx.AccessToken, ct);
            foreach (var document in documents)
            {
                if (document.Id == draftId || document.Status.Id is not (17000 or 17010))
                    continue;

                var values = DraftMapping.ToDictionary(document);
                if (!string.Equals(values.GetValueOrDefault("COMMON_COLUMNS_CUSTOMER_ACCOUNT"), account, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (DraftMapping.TryParseAmount(values.GetValueOrDefault(DraftMapping.AmountAttribute), out var other) && other > 0)
                    others.Add((document.Id, other));
            }
        }
        catch (BankApiException)
        {
            othersKnown = false;
        }

        var othersTotal = others.Sum(o => o.Amount);
        var remaining = balance - amount - othersTotal;
        var formula = others.Count > 0
            ? $"{F(balance)} − {F(amount)} − {F(othersTotal)} = {F(remaining)}"
            : $"{F(balance)} − {F(amount)} = {F(remaining)}";

        string status;
        string text;
        if (balance < amount)
        {
            status = "insufficient";
            text = $"Внимание: на счёте {account} {F(balance)} {currency}, а платёж — {F(amount)} {currency}; не хватает {F(amount - balance)} {currency}. " +
                   "Банк может отклонить платёж — пополните счёт или выберите другой счёт списания.";
        }
        else if (remaining < 0)
        {
            status = "tight";
            text = $"Внимание: на этот платёж денег хватает ({F(balance)} {currency} на счёте {account}), но вместе с другими подготовленными платежами " +
                   $"({others.Count} на {F(othersTotal)} {currency}) не хватит {F(-remaining)} {currency}.";
        }
        else
        {
            status = "ok";
            text = $"Остаток на счёте {account}: {F(balance)} {currency}; после этого платежа" +
                   (others.Count > 0 ? $" и ещё {others.Count} подготовленных на {F(othersTotal)} {currency}" : "") +
                   $" останется {F(remaining)} {currency}.";
        }

        return new
        {
            status,
            account,
            currency,
            balance = F(balance),
            amount = F(amount),
            otherPending = new { count = others.Count, total = F(othersTotal), known = othersKnown, ids = others.Select(o => o.Id).ToArray() },
            remaining = F(remaining),
            formula,
            text
        };
    }

    private static string F(decimal value) => value.ToString("0.00", Inv);
}
