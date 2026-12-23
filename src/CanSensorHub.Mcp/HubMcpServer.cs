using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using CanSensorHub.Core.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;

namespace CanSensorHub.Mcp;

/// <summary>
/// Serwer MCP w procesie Huba (docs/adr/0007). Nasłuchuje wyłącznie na 127.0.0.1 i wymaga tokenu.
/// Żądanie z nagłówkiem <c>Origin</c> pochodzi z przeglądarki, więc jest odrzucane; kontrola nagłówka
/// <c>Host</c> zamyka drogę przez podmianę nazwy DNS.
/// </summary>
public sealed class HubMcpServer(IMcpHost host, McpCallLog log) : IAsyncDisposable
{
    public const string Path = "/mcp";

    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private WebApplication? _app;
    private byte[] _token = [];

    public bool IsRunning => _app is not null;
    public int Port { get; private set; }

    public static string UrlFor(int port) => $"http://127.0.0.1:{port}{Path}";

    /// <summary>Nowy token obowiązuje od następnego żądania, bez ponownego uruchamiania.</summary>
    public void SetToken(string token) => Volatile.Write(ref _token, Encoding.UTF8.GetBytes(token));

    public async Task StartAsync(int port, string token, CancellationToken ct = default)
    {
        await _lifecycle.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_app is not null) return;
            SetToken(token);
            var app = Build(port);
            try
            {
                await app.StartAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                await app.DisposeAsync().ConfigureAwait(false);
                throw;
            }
            Port = port;
            _app = app;
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    public async Task StopAsync()
    {
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_app is not { } app) return;
            _app = null;
            // Trwające wait_for_frame nie może wstrzymywać zamykania aplikacji.
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            try { await app.StopAsync(limit.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            await app.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    private WebApplication Build(int port)
    {
        // Katalog aplikacji zamiast bieżącego: obcy appsettings.json nie może zmienić ustawień serwera.
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port));

        builder.Services.AddSingleton(host);
        builder.Services.AddSingleton<BusGate>();
        builder.Services
            .AddMcpServer(o =>
            {
                o.ServerInfo = new Implementation { Name = "CanSensorHub", Version = HubVersion };
                o.ServerInstructions =
                    "Podgląd magistrali CAN czujników przez działającą aplikację CanSensorHub. Wszystkie narzędzia tylko odczytują. " +
                    "Zacznij od get_connection i list_devices. Adresy węzłów podawaj szesnastkowo, np. \"0x05\". " +
                    "Czas ramek jest czasem lokalnym komputera; zegary węzłów pracują w UTC.";
            })
            .WithHttpTransport(o => o.Stateless = true)
            .WithTools<HubReadTools>(ToolJson)
            .WithRequestFilters(f => f.AddCallToolFilter(next => async (context, ct) =>
            {
                var time = DateTimeOffset.Now;
                var clock = Stopwatch.StartNew();
                CallToolResult result;
                try
                {
                    result = await next(context, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    result = Failure(ex);
                }
                var text = string.Concat(result.Content.OfType<TextContentBlock>().Select(t => t.Text));
                var ok = result.IsError != true;
                log.Add(new McpCall(time, context.Params?.Name ?? "?",
                    context.Params?.Arguments is { Count: > 0 } a ? JsonSerializer.Serialize(a, ToolJson) : "",
                    ok, ok ? $"{text.Length} znaków" : text, clock.ElapsedMilliseconds, McpCallLog.NoConsentNeeded));
                return result;
            }));

        var app = builder.Build();
        app.Use(GuardAsync);
        app.MapMcp(Path);
        return app;
    }

    private async Task GuardAsync(HttpContext context, RequestDelegate next)
    {
        var request = context.Request;
        var (status, reason) =
            request.Host.Host is not ("127.0.0.1" or "localhost") ? (StatusCodes.Status403Forbidden, "niedozwolona nazwa hosta") :
            request.Headers.ContainsKey("Origin") ? (StatusCodes.Status403Forbidden, "żądanie z przeglądarki (nagłówek Origin)") :
            !HasValidToken(request) ? (StatusCodes.Status401Unauthorized, "brak tokenu albo token nieważny") :
            (0, "");
        if (status == 0)
        {
            await next(context).ConfigureAwait(false);
            return;
        }
        log.Add(new McpCall(DateTimeOffset.Now, "(odrzucone żądanie)", "", false, reason, 0, McpCallLog.NoConsentNeeded));
        context.Response.StatusCode = status;
    }

    private bool HasValidToken(HttpRequest request)
    {
        const string scheme = "Bearer ";
        var header = request.Headers.Authorization.ToString();
        return header.StartsWith(scheme, StringComparison.OrdinalIgnoreCase) &&
               CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(header[scheme.Length..].Trim()), Volatile.Read(ref _token));
    }

    private static CallToolResult Failure(Exception ex) => new()
    {
        IsError = true,
        Content = [new TextContentBlock
        {
            Text = ex is McpToolException or NodeRequestException or InvalidOperationException ? ex.Message : $"{ex.GetType().Name}: {ex.Message}",
        }],
    };

    internal static string HubVersion =>
        (Assembly.GetEntryAssembly() ?? typeof(HubMcpServer).Assembly).GetName().Version?.ToString(3) ?? "0.0.0";

    /// <summary>Polskie znaki dosłownie i bez pustych pól — odpowiedzi czyta model, więc liczy się ich długość.</summary>
    private static readonly JsonSerializerOptions ToolJson = new(McpJsonUtilities.DefaultOptions)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);
}
