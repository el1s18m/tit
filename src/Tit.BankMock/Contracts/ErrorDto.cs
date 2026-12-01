namespace Tit.BankMock.Contracts;

public sealed record ErrorDto(
    DateTimeOffset Timestamp,
    int Status,
    string Error,
    string Message,
    string Path)
{
    public static ErrorDto From(int status, string message, string path) =>
        new(DateTimeOffset.UtcNow, status, ReasonPhrase(status), message, path);

    private static string ReasonPhrase(int status) => status switch
    {
        400 => "Bad Request",
        401 => "Unauthorized",
        403 => "Forbidden",
        404 => "Not Found",
        409 => "Conflict",
        422 => "Unprocessable Entity",
        500 => "Internal Server Error",
        502 => "Bad Gateway",
        504 => "Gateway Timeout",
        _ => "Error"
    };
}
