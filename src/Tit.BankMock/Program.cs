using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Tit.BankMock.Auth;
using Tit.BankMock.Contracts;
using Tit.BankMock.Data;
using Tit.BankMock.Domain;
using Tit.BankMock.Endpoints;
using Tit.BankMock.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

var dbPath = builder.Configuration["Database:Path"] ?? "bank.db";
builder.Services.AddDbContext<BankDbContext>(options =>
    options.UseSqlite($"Data Source={dbPath}"));
builder.Services.AddMockAuth(builder.Configuration);
builder.Services.AddScoped<IdempotencyService>();
builder.Services.AddSingleton<FaultInjector>();
builder.Services.AddSingleton<RequestLogWriter>();
builder.Services.AddScoped<RequestLog>();

var app = builder.Build();

var fixturesPath = Path.Combine(
    app.Environment.ContentRootPath,
    app.Configuration["Fixtures:Path"] ?? "Fixtures");

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<BankDbContext>();
    await FixtureSeeder.SeedAsync(db, fixturesPath);
}

app.UseMiddleware<RequestIdMiddleware>();
app.UseMiddleware<ExceptionMiddleware>();

// Пустые ответы платформы (401, 404 маршрута, 400 биндинга) тоже получают конверт.
app.UseStatusCodePages(async context =>
{
    var response = context.HttpContext.Response;
    if (response.HasStarted || response.ContentLength is not null
        || !string.IsNullOrEmpty(response.ContentType))
        return;

    var status = response.StatusCode;
    var message = status switch
    {
        400 => "Некорректный запрос: проверьте путь, тело и параметры",
        401 => "Требуется авторизация: передайте заголовок Authorization",
        403 => "Недостаточно прав для выполнения операции",
        404 => "Маршрут не найден",
        405 => "Метод не поддерживается для этого маршрута",
        415 => "Неподдерживаемый тип содержимого запроса",
        _ => "Ошибка обработки запроса"
    };

    response.ContentType = "application/json; charset=utf-8";
    var error = ErrorDto.From(status, message, context.HttpContext.Request.Path);
    await response.WriteAsync(JsonSerializer.Serialize(error, ExceptionMiddleware.Json));
});

app.UseAuthentication();
app.UseAuthorization();
app.UseMiddleware<RequestLog>();
app.UseMiddleware<FaultMiddleware>();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapDevEndpoints();
app.MapClientsEndpoints();
app.MapDocumentsEndpoints();
app.MapAccountsEndpoints();
app.MapMockAdminEndpoints();

app.Run();

public partial class Program;
