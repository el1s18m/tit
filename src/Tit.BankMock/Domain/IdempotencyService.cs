using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Tit.BankMock.Data;
using Tit.BankMock.Data.Entities;
using Tit.BankMock.Domain;

namespace Tit.BankMock.Domain;

public sealed record StoredResponse(int StatusCode, string Body);

/// <summary>
/// Защита от дублей: повтор с тем же ключом и тем же телом возвращает сохранённый ответ,
/// повтор с тем же ключом и другим телом — 409.
/// </summary>
public sealed class IdempotencyService(BankDbContext db)
{
    public static string Hash(string payload) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));

    public async Task<StoredResponse?> FindAsync(string key, string requestHash, CancellationToken ct)
    {
        var entry = await db.IdempotencyKeys
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.Key == key, ct);

        if (entry is null)
            return null;

        if (entry.RequestHash != requestHash)
            throw new BankApiException(409,
                "X-Idempotency-Key уже использован с другими параметрами запроса");

        if (entry.CreatedAt < DateTimeOffset.UtcNow.AddHours(-24))
            return null;

        return new StoredResponse(entry.StatusCode, entry.Body);
    }

    public async Task SaveAsync(string key, string requestHash, int statusCode, string body, CancellationToken ct)
    {
        db.IdempotencyKeys.Add(new IdempotencyEntity
        {
            Key = key,
            RequestHash = requestHash,
            StatusCode = statusCode,
            Body = body,
            CreatedAt = DateTimeOffset.UtcNow
        });

        await db.SaveChangesAsync(ct);
    }
}
