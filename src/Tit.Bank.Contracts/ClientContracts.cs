using System.Text.Json.Serialization;

namespace Tit.Bank.Contracts;

public sealed record ClientDto(
    [property: JsonPropertyName("Id")] long Id,
    string Name,
    BranchDto Branch,
    string Unp,
    ClientTypeDto Type,
    LawAddressDto LawAddress,
    ContactsDto? Contacts,
    string[] Accounts);

public sealed record BranchDto(int Id, string? Bic, string NameBic);

public sealed record ClientTypeDto(int Id, string NameShort, string Description);

public sealed record LawAddressDto(string Address, string Country, string? Region, string? Zip);

public sealed record ContactsDto(string? ChiefName, string? ChiefPhone);

/// <summary>Short organization entry for the cabinet's organization switcher.</summary>
public sealed record ClientSummaryDto(long Id, string Name, string Unp, string TypeNameShort);

public sealed record CounterpartyDto(
    [property: JsonPropertyName("counterparty_id")] string CounterpartyId,
    string Name,
    string Unp,
    string Account,
    string Bank,
    string Bic);
