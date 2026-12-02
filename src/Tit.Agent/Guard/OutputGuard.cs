using System.Text.RegularExpressions;

namespace Tit.Agent.Guard;

/// <summary>L5 output guard: never echo bearer tokens, JWTs or internal service fields.</summary>
public static partial class OutputGuard
{
    public static string Sanitize(string text)
    {
        var withoutLinks = WithoutLinks(text);
        var withoutBearer = Bearer().Replace(withoutLinks, "Bearer [redacted]");
        var withoutJwt = Jwt().Replace(withoutBearer, "[redacted-jwt]");
        var result = ServiceField().Replace(withoutJwt, "$1[redacted]");
        result = JsonPath().Replace(result, "параметр");
        result = ToolName().Replace(result, "");
        result = TechnicalToken().Replace(result, "");
        result = EmptyBackticks().Replace(result, "");
        return ExtraSpaces().Replace(result, " ").Trim();
    }

    /// <summary>Replies never point anywhere: a Markdown link keeps its text, bare addresses and
    /// "Источники: …" lines are dropped.</summary>
    public static string WithoutLinks(string text)
    {
        var result = MarkdownImage().Replace(text, "");
        result = MarkdownLink().Replace(result, "$1");
        result = SourcesLine().Replace(result, "");
        result = Url().Replace(result, "");
        result = EmptyBrackets().Replace(result, "");
        return result;
    }

    [GeneratedRegex(@"!\[[^\]]*\]\([^)]*\)")]
    private static partial Regex MarkdownImage();

    [GeneratedRegex(@"\[([^\]]+)\]\(\s*[^)\s]*(?:\s+""[^""]*"")?\s*\)")]
    private static partial Regex MarkdownLink();

    [GeneratedRegex(@"(?im)^[ \t>*_-]*(?:источник(?:и)?|ссылк(?:а|и)|sources?|references?)\s*(?:\(\d+\))?\s*:.*$\n?")]
    private static partial Regex SourcesLine();

    [GeneratedRegex(@"(?i)<?\b(?:https?://|ftp://|www\.)[^\s<>()\[\]""'«»]+>?|\b[a-z0-9-]+(?:\.[a-z0-9-]+)*\.(?:com|ru|by|org|net|io|dev|app)(?:/[^\s<>()""'«»]*)?(?=[\s.,;:!?)»]|$)")]
    private static partial Regex Url();

    [GeneratedRegex(@"\(\s*\)|\[\s*\]")]
    private static partial Regex EmptyBrackets();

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
