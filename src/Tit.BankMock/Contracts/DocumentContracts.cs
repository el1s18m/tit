namespace Tit.BankMock.Contracts;

public sealed record AttributeDto(string EnumName, string? Value);

public sealed record StatusDto(
    int Id,
    string Name,
    string? BusinessDescription,
    string? IconName,
    string? StatusColor);

public sealed record DocumentDto(
    long Id,
    string DocType,
    AttributeDto[] Attributes,
    StatusDto Status,
    long CustomerCreatorId,
    long? PostClientCreatorId,
    string ServiceType,
    bool IsFavorite);

public sealed record CurrencyDto(string Code, string AlphaCode);

public sealed record BalanceDto(
    string AccountNumber,
    long ClientId,
    CurrencyDto Currency,
    string Balance);
