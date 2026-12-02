using System.Text.RegularExpressions;

namespace Tit.Agent.Guard;

/// <summary>L5 output guard: never echo bearer tokens, JWTs or internal service fields.</summary>
public static partial class OutputGuard
{
    public static string Sanitize(string text)
    {
        var withoutBearer = Bearer().Replace(text, "Bearer [redacted]");
        var withoutJwt = Jwt().Replace(withoutBearer, "[redacted-jwt]");
        var result = ServiceField().Replace(withoutJwt, "$1[redacted]");
        result = JsonPath().Replace(result, "параметр");
        result = ToolName().Replace(result, "");
        result = TechnicalToken().Replace(result, "");
        result = EmptyBackticks().Replace(result, "");
        return ExtraSpaces().Replace(result, " ").Trim();
    }

    [GeneratedRegex(@"\b(?:client|counterparties|accounts|documents|drafts|finance|reports|confirmations)\.[a-z][a-z0-9_]*\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ToolName();

    [GeneratedRegex(@"\$(?:\.[A-Za-z_][A-Za-z0-9_]*|\[\d+\])+")]
    private static partial Regex JsonPath();

    [GeneratedRegex(@"\b(?:[A-Z][A-Z0-9]*(?:_[A-Z0-9]+)+|REJECTED|TIMEOUT|UNAUTHORIZED|FORBIDDEN|CONFLICT)\b")]
    private static partial Regex TechnicalToken();

    [GeneratedRegex(@"`[ \t]*`")]
    private static partial Regex EmptyBackticks();

    [GeneratedRegex(@"[ \t]{2,}")]
    private static partial Regex ExtraSpaces();

    [GeneratedRegex(@"Bearer\s+[A-Za-z0-9._~+/\-=]+", RegexOptions.IgnoreCase)]
    private static partial Regex Bearer();

    [GeneratedRegex(@"eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}")]
    private static partial Regex Jwt();

    [GeneratedRegex(@"(?i)\b(access_token|refresh_token|client_secret|signature)""?\s*[:=]\s*""?")]
    private static partial Regex ServiceField();
}
