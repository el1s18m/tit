namespace Tit.ToolGateway;

/// <summary>Gateway host. Kept in a namespace so it cannot collide with the mock's global Program.</summary>
public partial class Program
{
    public static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        var app = builder.Build();

        app.MapGet("/", () => "Tit.ToolGateway");

        app.Run();
    }
}
