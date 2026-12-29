using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Server;

if (args.Contains("--http", StringComparer.OrdinalIgnoreCase))
{
    var token = Environment.GetEnvironmentVariable("PROJECT_INTELLIGENCE_HTTP_TOKEN");
    if (string.IsNullOrWhiteSpace(token) || token.Length < 32)
    {
        throw new InvalidOperationException(
            "HTTP mode requires PROJECT_INTELLIGENCE_HTTP_TOKEN with at least 32 characters. Use a long, randomly generated bearer token.");
    }

    var portText = Environment.GetEnvironmentVariable("PROJECT_INTELLIGENCE_HTTP_PORT");
    var port = int.TryParse(portText, out var configuredPort) && configuredPort is >= 1024 and <= 65535
        ? configuredPort
        : 3001;

    var webBuilder = WebApplication.CreateBuilder();
    webBuilder.Logging.AddConsole();
    webBuilder.Services
        .AddMcpServer()
        .WithHttpTransport(options =>
        {
            options.SessionMode = HttpServerSessionMode.Stateless;
        })
        .WithToolsFromAssembly();

    var app = webBuilder.Build();

    // The HTTP listener is loopback-only and requires a bearer token.
    // A supported secure tunnel can forward ChatGPT traffic without exposing this port publicly.
    app.Use(async (context, next) =>
    {
        var host = context.Request.Host.Host;
        if (!string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsync("Invalid host.");
            return;
        }

        const string bearerPrefix = "Bearer ";
        var authorization = context.Request.Headers["Authorization"].ToString();
        var suppliedToken = authorization.StartsWith(bearerPrefix, StringComparison.OrdinalIgnoreCase)
            ? authorization[bearerPrefix.Length..]
            : string.Empty;

        var suppliedBytes = Encoding.UTF8.GetBytes(suppliedToken);
        var expectedBytes = Encoding.UTF8.GetBytes(token);
        if (!CryptographicOperations.FixedTimeEquals(suppliedBytes, expectedBytes))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        await next();
    });

    app.MapMcp();
    Console.Error.WriteLine($"Project Intelligence MCP endpoint listening on 127.0.0.1:{port}/mcp");
    await app.RunAsync($"http://127.0.0.1:{port}");
    return;
}

var builder = Host.CreateApplicationBuilder(args);

// MCP stdio uses stdout for protocol messages. Keep all application logs on stderr.
builder.Logging.AddConsole(options =>
{
    options.LogToStandardErrorThreshold = LogLevel.Trace;
});

builder.Services
    .AddMcpServer()
    .WithStdioServerTransport()
    .WithToolsFromAssembly();

await builder.Build().RunAsync();
