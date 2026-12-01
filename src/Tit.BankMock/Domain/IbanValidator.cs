using System.Text.RegularExpressions;

namespace Tit.BankMock.Domain;

/// <summary>
/// Проверка формы IBAN. Контрольная сумма mod-97 сознательно не проверяется:
/// часть синтетических IBAN из ТЗ её не проходит (см. docs/data-decisions.md).
/// </summary>
public static partial class IbanValidator
{
    public static bool HasValidShape(string? value) =>
        !string.IsNullOrWhiteSpace(value) && IbanShape().IsMatch(value);

    [GeneratedRegex("^BY[0-9A-Z]{26}$", RegexOptions.IgnoreCase)]
    private static partial Regex IbanShape();
}
