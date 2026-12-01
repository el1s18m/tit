namespace Tit.Bank.Contracts;

public sealed record SignDocumentRequest(
    long? SignerId,
    long? PostClientSignerId,
    string? SignType,
    string? Signature,
    string? CertificateSerial);
