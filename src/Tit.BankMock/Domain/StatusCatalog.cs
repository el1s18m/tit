namespace Tit.BankMock.Domain;

/// <summary>
/// Коды статусов документа. Значения 17010/17020/17041 взяты из ТЗ;
/// 17000 и 17030 — допущение, зафиксировано в docs/data-decisions.md.
/// </summary>
public static class StatusCatalog
{
    public const int Draft = 17000;
    public const int ReadyToSign = 17010;
    public const int Accepted = 17020;
    public const int Rejected = 17030;
    public const int Executed = 17041;

    public static readonly IReadOnlyDictionary<int, string> Names = new Dictionary<int, string>
    {
        [Draft] = "Черновик",
        [ReadyToSign] = "Готов к подписанию",
        [Accepted] = "Принят банком",
        [Rejected] = "Отклонен",
        [Executed] = "Исполнен"
    };

    public static readonly IReadOnlyDictionary<int, (string Icon, string Color)> Visuals =
        new Dictionary<int, (string, string)>
        {
            [Draft] = ("InProgress", "#F5A623"),
            [ReadyToSign] = ("Warning", "#F5A623"),
            [Accepted] = ("InProgress", "#2B7DE9"),
            [Rejected] = ("Error", "#E5484D"),
            [Executed] = ("Success", "#21A19A")
        };

    public static bool IsEditable(int statusId) => statusId is Draft or ReadyToSign;

    public static string Name(int statusId) =>
        Names.TryGetValue(statusId, out var name) ? name : "Неизвестный статус";
}
