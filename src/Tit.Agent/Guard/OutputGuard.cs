using System.Text.RegularExpressions;

namespace Tit.Agent.Guard;

/// <summary>L5 output guard: never echo bearer tokens, JWTs or internal service fields.</summary>
public static partial class OutputGuard
{
    public static string Sanitize(string text)
    {
        var withoutBearer = Bearer().Replace(text, "Bearer [redacted]");
        var withoutJwt = Jwt().Replace(withoutBearer, "[redacted-jwt]");
        return ServiceField().Replace(withoutJwt, "$1[redacted]");
    }

    [GeneratedRegex(@"Bearer\s+[A-Za-z0-9._~+/\-=]+", RegexOptions.IgnoreCase)]
    private static partial Regex Bearer();

    [GeneratedRegex(@"eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}")]
    private static partial Regex Jwt();

    [GeneratedRegex(@"(?i)\b(access_token|refresh_token|client_secret|signature)""?\s*[:=]\s*""?")]
    private static partial Regex ServiceField();
}
