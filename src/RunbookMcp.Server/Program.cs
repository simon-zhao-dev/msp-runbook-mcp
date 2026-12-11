using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RunbookMcp.Core;
using RunbookMcp.Server;

var builder = Host.CreateApplicationBuilder(args);

// stdout carries the MCP protocol, so every log line must go to stderr.
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);

// Data folder: --DataPath <folder>, or RUNBOOK_DATA, or the nearest data/ folder above the app.
var dataPath = DataFolder.Resolve(
    builder.Configuration["DataPath"] ?? Environment.GetEnvironmentVariable("RUNBOOK_DATA"));

// Load everything once at startup so bad data fails fast, before any client connects.
KnowledgeBase knowledgeBase;
try
{
    knowledgeBase = await SearchSetup.LoadAsync(dataPath, builder.Configuration);
}
catch (Exception ex) when (
    ex is SearchUnavailableException or EmbeddingCacheException or ArgumentException or InvalidOperationException
        or UriFormatException)
{
    // Problems with the search settings or embeddings: the message says what to do, so skip the stack trace.
    Console.Error.WriteLine($"Can't start: {ex.Message}");
    return 1;
}

builder.Services.AddSingleton(knowledgeBase);

builder.Services
    .AddMcpServer()
    .WithStdioServerTransport()
    .WithToolsFromAssembly();

var app = builder.Build();

app.Services.GetRequiredService<ILoggerFactory>()
    .CreateLogger("RunbookMcp")
    .LogInformation(
        "Loaded {ClientCount} clients from {DataPath} with {SearchMode} search",
        knowledgeBase.Clients.Count,
        dataPath,
        SearchSetup.GetMode(builder.Configuration));

await app.RunAsync();
return 0;
