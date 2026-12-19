using KiCad_MCP_NET.Config;
using KiCad_MCP_NET.Ipc;
using KiCad_MCP_NET.KiCad;
using KiCad_MCP_NET.Schematic;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var builder = Host.CreateApplicationBuilder(args);
builder.Logging.AddConsole(consoleLogOptions =>
{
    // Configure all logs to go to stderr (stdout carries the MCP protocol)
    consoleLogOptions.LogToStandardErrorThreshold = LogLevel.Trace;
});

builder.Services
    .AddSingleton<ConfigStore>()
    .AddSingleton<KiCadInstall>()
    .AddSingleton<ProjectLocator>()
    .AddSingleton<KiCadCli>()
    .AddSingleton<KiCadLauncher>()
    .AddSingleton<KiCadApiClient>()
    .AddSingleton<KiCadSession>()
    .AddSingleton<NetlistService>();

builder.Services
    .AddMcpServer()
    .WithStdioServerTransport()
    .WithToolsFromAssembly();

var app = builder.Build();

// Create ~/kicad-mcp-net/config.json with detected defaults on first start.
app.Services.GetRequiredService<ConfigStore>().Load();

await app.RunAsync();
