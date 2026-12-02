namespace Tit.ToolContracts;

/// <summary>
/// Плоские view-модели, общие для кабинета (gateway) и агента. Они не ссылаются
/// на банковские контракты: gateway сам проецирует DTO в эти типы.
/// </summary>
public sealed record AttributeView(string EnumName, string? Value);

public sealed record StatusView(int Id, string Name, string? IconName, string? StatusColor);

public sealed record CounterpartyView(
    string? Name, string? Unp, string? Account, string? Bank, string? Bic);

public sealed record DocumentView(
    long Id,
    string DocType,
    StatusView Status,
    bool IsFavorite,
    string? Number,
    string? Date,
    string? Amount,
    string? Currency,
    CounterpartyView Counterparty,
    string? DebitAccount,
    string? Purpose,
    AttributeView[] Attributes);

public sealed record AccountView(string Number, string Currency, string Balance, bool IsPrimary);

public sealed record ClientSummaryView(long Id, string Name, string Unp, string Type);

public sealed record ClientView(
    long Id, string Name, string Unp, string BranchBic, string BranchName,
    string Address, string[] Accounts);

public sealed record DraftView(long DraftId, string State, DocumentView Document);

public sealed record DashboardView(
    ClientView Client,
    AccountView[] Accounts,
    CounterpartyView[] Counterparties,
    DocumentView[] Documents);
