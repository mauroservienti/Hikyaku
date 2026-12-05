using Hikyaku.Configuration;
using Hikyaku.Messaging;
using Hikyaku.Storage;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddHikyakuEnvironmentVariables();
var settings = builder.AddHikyakuSettings();

var storage = new StorageConnectionFactory(settings);
builder.Services.AddSingleton(storage);
builder.Services.AddNServiceBusEndpoint(HikyakuEndpointConfiguration.Create(settings, storage));

var app = builder.Build();

app.MapGet("/health", () => Results.Ok());

app.Run();

public partial class Program;
