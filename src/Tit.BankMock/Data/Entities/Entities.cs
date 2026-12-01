namespace Tit.BankMock.Data.Entities;

public class ClientEntity
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string Unp { get; set; } = "";
    public int TypeId { get; set; }
    public string TypeNameShort { get; set; } = "";
    public string TypeDescription { get; set; } = "";
    public int BranchId { get; set; }
    public string? BranchBic { get; set; }
    public string BranchNameBic { get; set; } = "";
    public string LawAddress { get; set; } = "";
    public string Country { get; set; } = "БЕЛАРУСЬ";
    public string? Region { get; set; }
    public string? Zip { get; set; }
    public string? ChiefName { get; set; }
    public string? ChiefPhone { get; set; }
    public List<AccountEntity> Accounts { get; set; } = [];
}

public class AccountEntity
{
    public string AccountNumber { get; set; } = "";
    public long ClientId { get; set; }
    public decimal Amount { get; set; }
    public string CurrencyCode { get; set; } = "933";
    public string CurrencyAlpha { get; set; } = "BYN";
}

public class CounterpartyEntity
{
    public long ClientId { get; set; }
    public string CounterpartyId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Unp { get; set; } = "";
    public string Account { get; set; } = "";
    public string Bank { get; set; } = "";
    public string Bic { get; set; } = "";
}

public class DocumentEntity
{
    public long Id { get; set; }
    public long ClientId { get; set; }
    public string DocType { get; set; } = "PAYDOCBY";
    public string ServiceType { get; set; } = "MOBILE_CLIENT";
    public bool IsFavorite { get; set; }
    public long CustomerCreatorId { get; set; }
    public long? PostClientCreatorId { get; set; }
    public int StatusId { get; set; }
    public DateOnly DocDate { get; set; }
    public List<DocumentAttributeEntity> Attributes { get; set; } = [];
}

public class DocumentAttributeEntity
{
    public long Id { get; set; }
    public long DocumentId { get; set; }
    public string EnumName { get; set; } = "";
    public string? Value { get; set; }
}

public class IdempotencyEntity
{
    public string Key { get; set; } = "";
    public string RequestHash { get; set; } = "";
    public int StatusCode { get; set; }
    public string Body { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}
