using Hikyaku.Configuration;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddHikyakuEnvironmentVariables();
builder.AddHikyakuSettings();

var app = builder.Build();

app.MapGet("/health", () => Results.Ok());

app.Run();

public partial class Program;
