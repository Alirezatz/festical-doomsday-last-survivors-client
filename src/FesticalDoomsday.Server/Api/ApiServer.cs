using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FesticalDoomsday.Client.Services;
using FesticalDoomsday.Server.Backend;
using FesticalDoomsday.Server.Events;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Logging.Console;

namespace FesticalDoomsday.Server.Api;

/// <summary>
/// Builds and runs the headless HTTP API server. The shared Core backend runs
/// in-process; no desktop framework or CLI process is involved.
/// </summary>
public sealed class ApiServer : IAsyncDisposable
{
    public const string ServiceName = "FesticalDoomsday.Server";
    public const string Version = "4.4.0";

    private readonly WebApplication _app;
    private readonly BackendHost _backend;

    private ApiServer(WebApplication app, BackendHost backend, string baseAddress)
    {
        _app = app;
        _backend = backend;
        BaseAddress = baseAddress;
    }

    public IServiceProvider Services => _app.Services;

    public string BaseAddress { get; }

    public static async Task<ApiServer> StartAsync(
        ServerSettings settings,
        IBackendSession? backendSession = null,
        AccountStore? accountStore = null,
        CancellationToken cancellationToken = default)
    {
        // Validate again here so an embedded/test caller cannot bypass checks.
        ServerSettingsStore.ValidateForBind(settings);
        var bindAddress = ServerSettingsStore.ResolveBindAddress(settings);

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            Args = [],
            ApplicationName = typeof(ApiServer).Assembly.GetName().Name,
            ContentRootPath = AppContext.BaseDirectory,
            EnvironmentName = Environments.Production
        });

        builder.Logging.ClearProviders();
        builder.Logging.AddSimpleConsole(options =>
        {
            options.SingleLine = true;
            options.TimestampFormat = "HH:mm:ss ";
            options.ColorBehavior = LoggerColorBehavior.Disabled;
        });
        builder.Logging.SetMinimumLevel(LogLevel.Warning);

        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Listen(bindAddress, settings.Port);
        });

        builder.Services.Configure<JsonOptions>(options =>
        {
            options.SerializerOptions.PropertyNameCaseInsensitive = true;
            options.SerializerOptions.WriteIndented = false;
        });

        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton<EventHub>();
        builder.Services.AddSingleton<IBackendSession>(backendSession ?? new BackendBridgeSession());
        builder.Services.AddSingleton<BackendHost>();
        builder.Services.AddSingleton(accountStore ?? new AccountStore(AccountStore.DefaultRegistryPath));
        builder.Services.AddOpenApi();

        var app = builder.Build();

        // One error boundary: never leak stack traces or request data (which can
        // include account paths or API keys) in responses or logs.
        app.Use(async (context, next) =>
        {
            try
            {
                await next();
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                // Client disconnected.
            }
            catch (BadHttpRequestException)
            {
                if (!context.Response.HasStarted)
                {
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    await context.Response.WriteAsJsonAsync(new
                    {
                        error = new { code = "bad_request", message = "The request is invalid." }
                    });
                }
            }
            catch (JsonException)
            {
                if (!context.Response.HasStarted)
                {
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    await context.Response.WriteAsJsonAsync(new
                    {
                        error = new
                        {
                            code = "invalid_json",
                            message = "The request body is not valid JSON for this endpoint."
                        }
                    });
                }
            }
            catch (Exception exception)
            {
                var logger = context.RequestServices.GetRequiredService<ILogger<ApiServer>>();
                logger.LogError("Unhandled request error: {Message}", exception.Message);
                if (!context.Response.HasStarted)
                {
                    context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                    await context.Response.WriteAsJsonAsync(new
                    {
                        error = new
                        {
                            code = "internal_error",
                            message = "An unexpected server error occurred."
                        }
                    });
                }
            }
        });

        // API-key authentication applies to every route once an ApiKey is set.
        // A non-loopback binding cannot start without one (validated above).
        if (settings.ApiKeyRequired)
        {
            var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(settings.ApiKey));
            app.Use(async (context, next) =>
            {
                if (!HasValidApiKey(context.Request, expectedHash))
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    context.Response.Headers.WWWAuthenticate = "ApiKey";
                    await context.Response.WriteAsJsonAsync(new
                    {
                        error = new
                        {
                            code = "unauthorized",
                            message = "A valid API key is required. Send X-API-Key or Authorization: Bearer <key>."
                        }
                    });
                    return;
                }

                await next();
            });
        }

        app.MapOpenApi("/api/v1/openapi.json");
        app.MapApiEndpoints();

        try
        {
            await app.StartAsync(cancellationToken);
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }

        var backend = app.Services.GetRequiredService<BackendHost>();
        try
        {
            backend.Start();
        }
        catch
        {
            await app.StopAsync(TimeSpan.FromSeconds(5));
            await app.DisposeAsync();
            throw;
        }

        var hostForUrl = bindAddress.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
            ? $"[{bindAddress}]"
            : bindAddress.ToString();
        return new ApiServer(app, backend, $"http://{hostForUrl}:{settings.Port}");
    }

    public Task WaitForShutdownAsync(CancellationToken cancellationToken = default) =>
        _app.WaitForShutdownAsync(cancellationToken);

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _app.StopAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception)
        {
            // Shutdown continues even when the host is already stopping.
        }

        _backend.Dispose();
        await _app.DisposeAsync();
    }

    private static bool HasValidApiKey(HttpRequest request, byte[] expectedHash)
    {
        string? provided = null;
        if (request.Headers.TryGetValue("X-API-Key", out var headerValues))
        {
            provided = headerValues.FirstOrDefault();
        }

        if (string.IsNullOrEmpty(provided) &&
            request.Headers.TryGetValue("Authorization", out var authorizationValues))
        {
            var authorization = authorizationValues.FirstOrDefault();
            const string prefix = "Bearer ";
            if (authorization is not null &&
                authorization.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                provided = authorization[prefix.Length..].Trim();
            }
        }

        if (string.IsNullOrEmpty(provided))
            return false;

        var providedHash = SHA256.HashData(Encoding.UTF8.GetBytes(provided));
        return CryptographicOperations.FixedTimeEquals(providedHash, expectedHash);
    }
}
