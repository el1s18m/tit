using Microsoft.EntityFrameworkCore;
using Tit.BankMock.Auth;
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

app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapDevEndpoints();
app.MapClientsEndpoints();
app.MapDocumentsEndpoints();
app.MapAccountsEndpoints();

app.Run();

public partial class Program;
