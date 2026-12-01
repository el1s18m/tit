namespace Tit.BankMock.Domain;

/// <summary>
/// Ошибка, которую мок осознанно возвращает клиенту с конкретным HTTP-кодом.
/// </summary>
public sealed class BankApiException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}
