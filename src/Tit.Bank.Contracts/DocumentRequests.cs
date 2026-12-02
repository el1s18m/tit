namespace Tit.Bank.Contracts;

public sealed record CreateDocumentRequest(
    string? DocType,
    string? ServiceType,
    long? CustomerCreatorId,
    List<AttributeInput>? Attributes = null);

public sealed record PatchDocumentRequest(
    bool? IsFavorite,
    List<AttributeInput>? Attributes);

public sealed record AttributeInput(string? EnumName, string? Value);
