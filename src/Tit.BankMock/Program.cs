using Microsoft.EntityFrameworkCore;
using Tit.BankMock.Data;

var builder = WebApplication.CreateBuilder(args);

var dbPath = builder.Configuration["Database:Path"] ?? "bank.db";
builder.Services.AddDbContext<BankDbContext>(options =>
    options.UseSqlite($"Data Source={dbPath}"));

var app = builder.Build();

var fixturesPath = Path.Combine(
    app.Environment.ContentRootPath,
    app.Configuration["Fixtures:Path"] ?? "Fixtures");

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<BankDbContext>();
    await FixtureSeeder.SeedAsync(db, fixturesPath);
}

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.Run();

public partial class Program;
