using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;
using RdpHub.Core.Agent;
using RdpHub.Platform;

namespace RdpHub.Agent;

/// <param name="Port">TCP port; the endpoint is http://host:port/mcp.</param>
/// <param name="AllowNetwork">Listen on every network card (allow-list applies) instead of this PC only.</param>
public sealed record AgentServerOptions(int Port, bool AllowNetwork, IReadOnlyList<string> AllowedNetworks, string Token);

/// <summary>
/// RDP Hub's MCP server for AI agents (Streamable HTTP). Every request is checked before the MCP layer sees it:
/// the caller's address must be this PC or in the allow-list, and it must present the access token.
/// </summary>
public sealed class AgentServer : IAsyncDisposable
{
    public const string Path = "/mcp";

    private static readonly object ClientKey = new();

    private WebApplication? _app;

    public bool IsRunning => _app is not null;

    public AgentServerOptions? Options { get; private set; }

    /// <exception cref="IOException">The port is in use or can't be opened.</exception>
    public async Task StartAsync(AgentServerOptions options, IAgentHost host)
    {
        await StopAsync();
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            if (options.AllowNetwork)
            {
                kestrel.Listen(IPAddress.IPv6Any, options.Port); // Dual-mode: IPv4 and IPv6 on every network card.
            }
            else
            {
                kestrel.Listen(IPAddress.Loopback, options.Port);
                kestrel.Listen(IPAddress.IPv6Loopback, options.Port);
            }
        });
        builder.Services.AddSingleton(host);
        builder.Services.AddHttpContextAccessor();
        builder.Services
            .AddMcpServer(mcp =>
            {
                mcp.ServerInfo = new Implementation { Name = "rdphub", Title = "RDP Hub", Version = Application.ProductVersion };
                mcp.ServerInstructions = RdpHubTools.Instructions;
            })
            .WithHttpTransport(http => http.Stateless = true)
            .WithTools<RdpHubTools>();

        var app = builder.Build();
        var lastRefusalLogged = new System.Collections.Concurrent.ConcurrentDictionary<string, DateTime>();
        void LogRefusal(string client, string why)
        {
            // At most one line per address every 30 seconds, so a flood can't push real entries out of the log.
            var now = DateTime.UtcNow;
            if (lastRefusalLogged.TryGetValue(client, out var last) && now - last < TimeSpan.FromSeconds(30)) return;
            lastRefusalLogged[client] = now;
            host.Log(client, "refused", why);
        }

        app.Use(async (context, next) =>
        {
            var remote = context.Connection.RemoteIpAddress ?? IPAddress.None;
            if (!AgentAccess.IsAllowed(remote, options.AllowNetwork, options.AllowedNetworks))
            {
                LogRefusal(remote.ToString(), "address not allowed");
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            // Agents don't send an Origin header; web pages do. Refuse browsers outright (defence in depth).
            if (context.Request.Headers.ContainsKey("Origin"))
            {
                LogRefusal(remote.ToString(), "request from a web page (Origin header)");
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            if (!AgentAccess.TokenMatches(context.Request.Headers.Authorization, options.Token))
            {
                LogRefusal(remote.ToString(), "missing or wrong access token");
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                context.Response.Headers.WWWAuthenticate = "Bearer";
                return;
            }
            context.Items[ClientKey] = Identify(context); // Now, while the caller is sure to be connected.
            await next(context);
        });
        app.MapMcp(Path);

        try
        {
            await app.StartAsync();
        }
        catch (Exception ex)
        {
            await app.DisposeAsync();
            throw new IOException($"The agent server couldn't listen on port {options.Port}: {ex.Message}", ex);
        }
        _app = app;
        Options = options;
    }

    /// <summary>
    /// Who is asking, for the log, approvals and turns: the address, or for a caller on this PC the program and its
    /// process id, since every agent here has the same address. Agents inside one program can't be told apart.
    /// </summary>
    public static string ClientOf(HttpContext? context) => context?.Items[ClientKey] as string ?? "unknown";

    private static string Identify(HttpContext context)
    {
        var connection = context.Connection;
        var address = connection.RemoteIpAddress ?? IPAddress.None;
        var program = connection.LocalIpAddress is { } local
            ? CallerProcess.Describe(new IPEndPoint(address, connection.RemotePort), new IPEndPoint(local, connection.LocalPort))
            : null;
        // Not the address too: one program may use both 127.0.0.1 and ::1.
        return program is null ? address.ToString() : $"this PC, {program}";
    }

    public async Task StopAsync()
    {
        var app = _app;
        _app = null;
        Options = null;
        if (app is not null)
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    public ValueTask DisposeAsync() => new(StopAsync());
}
