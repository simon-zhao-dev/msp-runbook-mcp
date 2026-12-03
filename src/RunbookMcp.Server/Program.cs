using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RunbookMcp.Core;

var builder = Host.CreateApplicationBuilder(args);

// stdout carries the MCP protocol, so every log line must go to stderr.
builder.Logging.AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Trace);

// Data folder: --DataPath <folder>, or RUNBOOK_DATA, or the nearest data/ folder above the app.
var dataPath = DataFolder.Resolve(
    builder.Configuration["DataPath"] ?? Environment.GetEnvironmentVariable("RUNBOOK_DATA"));

// Load everything once at startup so bad data fails fast, before any client connects.
var knowledgeBase = KnowledgeBase.Load(dataPath);
builder.Services.AddSingleton(knowledgeBase);

builder.Services
    .AddMcpServer()
    .WithStdioServerTransport()
    .WithToolsFromAssembly();

var app = builder.Build();

app.Services.GetRequiredService<ILoggerFactory>()
    .CreateLogger("RunbookMcp")
    .LogInformation(
        "Loaded {ClientCount} clients from {DataPath}",
        knowledgeBase.Clients.Count,
        dataPath);

await app.RunAsync();
