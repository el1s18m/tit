using System.Security.Claims;
using Tit.BankMock.Domain;

namespace Tit.BankMock.Infrastructure;

public static class ClaimsPrincipalExtensions
{
    public static long? ClientId(this ClaimsPrincipal user) =>
        long.TryParse(user.FindFirst("client_id")?.Value, out var id) ? id : null;

    /// <summary>Клиент может работать только со своими данными.</summary>
    public static void EnsureOwnClient(this ClaimsPrincipal user, long clientId)
    {
        if (user.ClientId() != clientId)
            throw new BankApiException(403,
                $"Недостаточно прав доступа к данным клиента {clientId}");
    }
}
