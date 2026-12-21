using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FesticalDoomsday.Client.Services;
using FesticalDoomsday.Server;
using FesticalDoomsday.Server.Api;
using FesticalDoomsday.Server.Backend;

namespace FesticalDoomsday.Client.Tests;

public sealed class ServerSettingsTests
{
    private static string TempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "festical-server-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    [Fact]
    public void LoadOrCreate_CreatesDefaultSettingNextToExecutableAndNeverOverwrites()
    {
        var directory = TempDirectory();
        try
        {
            var path = Path.Combine(directory, "setting.json");
            var first = ServerSettingsStore.LoadOrCreate(path);

            Assert.True(first.Created);
            Assert.Equal("127.0.0.1", first.Settings.Host);
            Assert.Equal(5000, first.Settings.Port);
            Assert.Equal(string.Empty, first.Settings.ApiKey);
            Assert.True(File.Exists(path));
            var createdText = File.ReadAllText(path);
            Assert.Contains("\"Host\": \"127.0.0.1\"", createdText);
            Assert.Contains("\"Port\": 5000", createdText);
            Assert.Contains("\"ApiKey\": \"\"", createdText);
            Assert.DoesNotContain("ApiKeyRequired", createdText);
            Assert.Equal(Path.Combine(AppContext.BaseDirectory, "setting.json"), ServerSettingsStore.DefaultPath);

            var customText = """
                {
                  "Host": "localhost",
                  "Port": 5123,
                  "ApiKey": "user-secret"
                }
                """;
            File.WriteAllText(path, customText);
            var second = ServerSettingsStore.LoadOrCreate(path);

            Assert.False(second.Created);
            Assert.Equal("localhost", second.Settings.Host);
            Assert.Equal(5123, second.Settings.Port);
            Assert.Equal("user-secret", second.Settings.ApiKey);
            Assert.Equal(customText, File.ReadAllText(path));
            Assert.DoesNotContain("user-secret", second.Settings.ToString());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("localhost", true)]
    [InlineData("::1", true)]
    [InlineData("0.0.0.0", false)]
    [InlineData("::", false)]
    [InlineData("192.168.1.10", false)]
    public void IsLoopbackHost_IdentifiesLoopbackCorrectly(string host, bool expected)
    {
        Assert.Equal(expected, ServerSettingsStore.IsLoopbackHost(host));
    }

    [Theory]
    [InlineData("not a host")]
    [InlineData("999.1.1.1")]
    [InlineData("-bad.example.com")]
    [InlineData("")]
    public void IsValidHost_RejectsInvalidHosts(string host)
    {
        Assert.False(ServerSettingsStore.IsValidHost(host));
    }

    [Fact]
    public void Parse_RejectsInvalidPortAndInvalidJsonWithoutOverwriting()
    {
        var directory = TempDirectory();
        try
        {
            var path = Path.Combine(directory, "setting.json");
            var invalid = """{ "Host": "127.0.0.1", "Port": 70000, "ApiKey": "" }""";
            File.WriteAllText(path, invalid);
            var exception = Assert.Throws<ServerConfigurationException>(() =>
            {
                ServerSettingsStore.LoadOrCreate(path);
            });
            Assert.Contains("Port", exception.Message);
            Assert.Equal(invalid, File.ReadAllText(path));

            File.WriteAllText(path, "not json");
            Assert.Throws<ServerConfigurationException>(() =>
            {
                ServerSettingsStore.LoadOrCreate(path);
            });
            Assert.Equal("not json", File.ReadAllText(path));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ValidateForBind_RequiresApiKeyForNonLoopbackBindings()
    {
        var publicSettings = new ServerSettings { Host = "0.0.0.0", Port = 5000, ApiKey = "" };
        var exception = Assert.Throws<ServerConfigurationException>(
            () => ServerSettingsStore.ValidateForBind(publicSettings));
        Assert.Contains("ApiKey", exception.Message);

        var secured = new ServerSettings { Host = "0.0.0.0", Port = 5000, ApiKey = "secret" };
        ServerSettingsStore.ValidateForBind(secured);

        var invalidPort = new ServerSettings { Host = "127.0.0.1", Port = 0, ApiKey = "" };
        Assert.Throws<ServerConfigurationException>(() => ServerSettingsStore.ValidateForBind(invalidPort));
    }
}

public sealed class FakeBackendSession : IBackendSession
{
    private readonly object _lock = new();
    private bool _running;

    public List<JsonElement> Commands { get; } = [];

    public bool IsRunning
    {
        get { lock (_lock) return _running && !Disposed; }
    }

    public bool Disposed { get; private set; }

    public event Action<string>? EventReceived;

    public void Start()
    {
        lock (_lock)
            _running = true;
    }

    public void Send(object command)
    {
        if (!IsRunning)
            throw new InvalidOperationException("fake backend is not running.");
        var element = JsonSerializer.SerializeToElement(command);
        lock (_lock)
            Commands.Add(element);
    }

    public void Emit(object payload) =>
        EventReceived?.Invoke(JsonSerializer.Serialize(payload));

    public JsonElement LastCommand()
    {
        lock (_lock)
            return Commands[^1].Clone();
    }

    public IReadOnlyList<JsonElement> SnapshotCommands()
    {
        lock (_lock)
            return Commands.Select(command => command.Clone()).ToArray();
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _running = false;
            Disposed = true;
        }
    }
}

public sealed class ServerApiTests
{
    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static string TempDirectory()
    {
        var directory = Path.Combine(Path.GetTempPath(), "festical-api-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static async Task<ApiServer> StartServerAsync(
        FakeBackendSession backend,
        AccountStore store,
        string apiKey = "")
    {
        var settings = new ServerSettings
        {
            Host = "127.0.0.1",
            Port = FreePort(),
            ApiKey = apiKey
        };
        return await ApiServer.StartAsync(settings, backend, store);
    }

    [Fact]
    public async Task HealthStatusAndOpenApi_WorkAndOpenApiDocumentsRoutes()
    {
        var directory = TempDirectory();
        var backend = new FakeBackendSession();
        var store = new AccountStore(Path.Combine(directory, "accounts.json"));
        await using var server = await StartServerAsync(backend, store);
        using var client = new HttpClient { BaseAddress = new Uri(server.BaseAddress) };

        var health = await client.GetAsync("/api/v1/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        using (var document = JsonDocument.Parse(await health.Content.ReadAsStringAsync()))
        {
            Assert.Equal("ok", document.RootElement.GetProperty("status").GetString());
            Assert.Equal("FesticalDoomsday.Server", document.RootElement.GetProperty("service").GetString());
        }

        backend.Emit(new { type = "connection", account = "/tmp/a.json", connected = true });
        var status = await client.GetAsync("/api/v1/status");
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        using (var document = JsonDocument.Parse(await status.Content.ReadAsStringAsync()))
        {
            var root = document.RootElement;
            Assert.True(root.GetProperty("backend").GetProperty("running").GetBoolean());
            Assert.Equal(1, root.GetProperty("backend").GetProperty("connectedAccountCount").GetInt32());
            Assert.Equal("/tmp/a.json", root.GetProperty("backend").GetProperty("connectedAccounts")[0].GetString());
            Assert.False(root.GetProperty("apiKeyRequired").GetBoolean());
        }

        var openApi = await client.GetAsync("/api/v1/openapi.json");
        Assert.Equal(HttpStatusCode.OK, openApi.StatusCode);
        using (var document = JsonDocument.Parse(await openApi.Content.ReadAsStringAsync()))
        {
            var paths = document.RootElement.GetProperty("paths");
            Assert.True(paths.TryGetProperty("/api/v1/health", out _));
            Assert.True(paths.TryGetProperty("/api/v1/accounts/connect", out _));
            Assert.True(paths.TryGetProperty("/api/v1/events", out _));
        }

        Directory.Delete(directory, recursive: true);
    }

    [Theory]
    [InlineData("/api/v1/accounts/connect", "{\"account\":\"a.json\"}", "connect")]
    [InlineData("/api/v1/accounts/disconnect", "{\"account\":\"a.json\"}", "disconnect")]
    [InlineData("/api/v1/accounts/bag", "{\"account\":\"a.json\"}", "bag_items")]
    [InlineData("/api/v1/accounts/items/use", "{\"account\":\"a.json\",\"itemId\":5,\"count\":2}", "item_use")]
    [InlineData("/api/v1/accounts/statistics", "{\"account\":\"a.json\"}", "account_stats")]
    [InlineData("/api/v1/accounts/city-growth/toggle", "{\"account\":\"a.json\"}", "city_growth_toggle")]
    [InlineData("/api/v1/accounts/city-growth/poll", "{\"account\":\"a.json\"}", "city_growth_poll")]
    [InlineData("/api/v1/accounts/city-growth/stop", "{\"account\":\"a.json\"}", "city_growth_stop")]
    [InlineData("/api/v1/accounts/city/queue/refresh", "{\"account\":\"a.json\"}", "city_queue_refresh")]
    [InlineData("/api/v1/accounts/alliance/refresh", "{\"account\":\"a.json\"}", "guild_refresh")]
    [InlineData("/api/v1/accounts/alliance/join", "{\"account\":\"a.json\",\"guildId\":77}", "guild_join")]
    [InlineData("/api/v1/accounts/alliance/join-by-name", "{\"account\":\"a.json\",\"guildName\":\"[ABC]Test\"}", "guild_join_by_name")]
    [InlineData("/api/v1/accounts/alliance/leave", "{\"account\":\"a.json\"}", "guild_leave")]
    [InlineData("/api/v1/accounts/alliance/auto-help", "{\"account\":\"a.json\",\"enabled\":true}", "alliance_auto_help")]
    [InlineData("/api/v1/accounts/alliance/help-mode", "{\"account\":\"a.json\",\"mode\":\"fast\"}", "alliance_help_mode")]
    [InlineData("/api/v1/accounts/alliance/technology/status", "{\"account\":\"a.json\"}", "alliance_tech_status")]
    [InlineData("/api/v1/accounts/alliance/technology/donate", "{\"account\":\"a.json\",\"count\":2}", "alliance_tech_donate")]
    [InlineData("/api/v1/automation/auto-connect", "{\"enabled\":true}", "auto_connect_set")]
    [InlineData("/api/v1/automation/rewards/collect", "{\"enabled\":true}", "gift_collect_set")]
    [InlineData("/api/v1/automation/alliance-tech", "{\"enabled\":false}", "alliance_tech_set")]
    [InlineData("/api/v1/accounts/farm/plan", "{\"account\":\"a.json\",\"plan\":{\"enabled\":false,\"slotLimit\":5,\"slots\":[]}}", "farm_plan")]
    [InlineData("/api/v1/accounts/farm/state", "{\"account\":\"a.json\"}", "farm_state")]
    [InlineData("/api/v1/accounts/farm/recall", "{\"account\":\"a.json\",\"subType\":0}", "farm_recall")]
    [InlineData("/api/v1/accounts/farm/resume", "{\"account\":\"a.json\",\"subType\":1}", "farm_resume")]
    [InlineData("/api/v1/accounts/bounty/auto", "{\"account\":\"a.json\",\"enabled\":true}", "bounty_auto")]
    [InlineData("/api/v1/accounts/bounty/spin", "{\"account\":\"a.json\",\"enabled\":true}", "bounty_spin")]
    [InlineData("/api/v1/accounts/refinery/start", "{\"account\":\"a.json\",\"mode\":\"plant=1\"}", "refinery_start")]
    [InlineData("/api/v1/accounts/refinery/stop", "{\"account\":\"a.json\"}", "refinery_stop")]
    [InlineData("/api/v1/accounts/refinery/query", "{\"account\":\"a.json\"}", "refinery_query")]
    [InlineData("/api/v1/accounts/growup/start", "{\"account\":\"a.json\",\"mode\":\"city\",\"heroes\":true}", "growup_start")]
    [InlineData("/api/v1/accounts/growup/stop", "{\"account\":\"a.json\"}", "growup_stop")]
    [InlineData("/api/v1/accounts/growup/resource-decision", "{\"account\":\"a.json\",\"requestId\":\"r1\",\"approved\":true}", "growup_resource_decision")]
    [InlineData("/api/v1/accounts/transport/info", "{\"account\":\"a.json\"}", "transport_info")]
    [InlineData("/api/v1/accounts/transport/capacity", "{\"account\":\"a.json\",\"targetId\":9}", "transport_capacity")]
    [InlineData("/api/v1/accounts/transport/send", "{\"account\":\"a.json\",\"targetId\":9,\"subType\":1,\"amount\":100}", "transport_send")]
    [InlineData("/api/v1/system/ping", "{}", "ping")]
    public async Task PostEndpoints_ForwardExistingBackendCommands(string path, string body, string expectedAction)
    {
        var directory = TempDirectory();
        var backend = new FakeBackendSession();
        var store = new AccountStore(Path.Combine(directory, "accounts.json"));
        await using var server = await StartServerAsync(backend, store);
        using var client = new HttpClient { BaseAddress = new Uri(server.BaseAddress) };

        var response = await client.PostAsync(path,
            new StringContent(body, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);

        var command = backend.LastCommand();
        Assert.Equal(expectedAction, command.GetProperty("action").GetString());
        if (command.TryGetProperty("account", out var account))
            Assert.False(string.IsNullOrWhiteSpace(account.GetString()));

        Directory.Delete(directory, recursive: true);
    }

    [Fact]
    public async Task InvalidInput_ReturnsValidationErrorsAndDoesNotQueueCommands()
    {
        var directory = TempDirectory();
        var backend = new FakeBackendSession();
        var store = new AccountStore(Path.Combine(directory, "accounts.json"));
        await using var server = await StartServerAsync(backend, store);
        using var client = new HttpClient { BaseAddress = new Uri(server.BaseAddress) };

        var cases = new (string Path, string Body)[]
        {
            ("/api/v1/accounts/connect", "{}"),
            ("/api/v1/accounts/connect", "{\"account\":\"a.json\",\"customServerHost\":\"not a server\"}"),
            ("/api/v1/accounts/transport/send", "{\"account\":\"a.json\",\"targetId\":0,\"subType\":1,\"amount\":5}"),
            ("/api/v1/accounts/alliance/help-mode", "{\"account\":\"a.json\",\"mode\":\"warp\"}"),
            ("/api/v1/accounts/growup/start", "{\"account\":\"a.json\"}"),
            ("/api/v1/accounts/farm/plan", "{\"account\":\"a.json\",\"plan\":[]}"),
            ("/api/v1/automation/auto-connect", "{}"),
            ("/api/v1/accounts/items/use", "{\"account\":\"a.json\",\"itemId\":0,\"count\":0}")
        };

        foreach (var (path, body) in cases)
        {
            var response = await client.PostAsync(path,
                new StringContent(body, Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("validation_error", document.RootElement.GetProperty("error").GetProperty("code").GetString());
        }

        Assert.Empty(backend.SnapshotCommands());
        Directory.Delete(directory, recursive: true);
    }

    [Fact]
    public async Task ApiKey_ProtectsAllRoutesWhenConfigured()
    {
        var directory = TempDirectory();
        var backend = new FakeBackendSession();
        var store = new AccountStore(Path.Combine(directory, "accounts.json"));
        const string key = "test-secret-key";
        await using var server = await StartServerAsync(backend, store, key);
        using var client = new HttpClient { BaseAddress = new Uri(server.BaseAddress) };

        var unauthorized = await client.GetAsync("/api/v1/health");
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
        Assert.DoesNotContain(key, await unauthorized.Content.ReadAsStringAsync());

        var wrong = new HttpRequestMessage(HttpMethod.Get, "/api/v1/health");
        wrong.Headers.Add("X-API-Key", "wrong");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(wrong)).StatusCode);

        var header = new HttpRequestMessage(HttpMethod.Get, "/api/v1/health");
        header.Headers.Add("X-API-Key", key);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(header)).StatusCode);

        var bearer = new HttpRequestMessage(HttpMethod.Get, "/api/v1/health");
        bearer.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(bearer)).StatusCode);

        Directory.Delete(directory, recursive: true);
    }

    [Fact]
    public async Task AccountManagement_AddsListsRemovesAndPreservesAccountFile()
    {
        var directory = TempDirectory();
        var accountPath = Path.Combine(directory, "account.json");
        await File.WriteAllTextAsync(accountPath, """
            {
              "ls_request": {
                "account": 12345,
                "web_session": "session-token",
                "udid": "udid-1"
              },
              "device_id": "device-1",
              "custom_name": "Test Account"
            }
            """);
        var hashBefore = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(accountPath)));

        var registryPath = Path.Combine(directory, "accounts.json");
        var backend = new FakeBackendSession();
        var store = new AccountStore(registryPath);
        await using var server = await StartServerAsync(backend, store);
        using var client = new HttpClient { BaseAddress = new Uri(server.BaseAddress) };

        var created = await client.PostAsJsonAsync("/api/v1/accounts", new { account = accountPath });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using (var document = JsonDocument.Parse(await created.Content.ReadAsStringAsync()))
        {
            Assert.Equal(Path.GetFullPath(accountPath), document.RootElement.GetProperty("account").GetString());
            Assert.Equal("12345", document.RootElement.GetProperty("accountId").GetString());
            Assert.Equal("Test Account", document.RootElement.GetProperty("name").GetString());
        }

        var duplicate = await client.PostAsJsonAsync("/api/v1/accounts", new { account = accountPath });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        var listed = await client.GetAsync("/api/v1/accounts");
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        using (var document = JsonDocument.Parse(await listed.Content.ReadAsStringAsync()))
        {
            Assert.Single(document.RootElement.GetProperty("accounts").EnumerateArray());
        }

        var removed = await client.DeleteAsync(
            "/api/v1/accounts?account=" + Uri.EscapeDataString(accountPath));
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Equal("remove", backend.LastCommand().GetProperty("action").GetString());
        Assert.Empty(store.Load());

        var hashAfter = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(accountPath)));
        Assert.Equal(hashBefore, hashAfter);

        var missing = await client.DeleteAsync(
            "/api/v1/accounts?account=" + Uri.EscapeDataString(accountPath));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        Directory.Delete(directory, recursive: true);
    }

    [Fact]
    public async Task EventStream_DeliversBackendEventsAndLogsEndpointKeepsHistory()
    {
        var directory = TempDirectory();
        var backend = new FakeBackendSession();
        var store = new AccountStore(Path.Combine(directory, "accounts.json"));
        await using var server = await StartServerAsync(backend, store);
        using var client = new HttpClient { BaseAddress = new Uri(server.BaseAddress) };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/events");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);

        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var reader = new StreamReader(stream);

        Assert.Equal(": connected", await reader.ReadLineAsync(timeout.Token));
        await reader.ReadLineAsync(timeout.Token); // blank separator line

        backend.Emit(new { type = "log", account = "acc", level = "info", message = "hello sse" });
        backend.Emit(new { type = "pong" });

        string? eventPayload = null;
        while (eventPayload is null)
        {
            var line = await reader.ReadLineAsync(timeout.Token);
            Assert.NotNull(line);
            if (line.StartsWith("data: ", StringComparison.Ordinal))
                eventPayload = line["data: ".Length..];
        }

        using (var document = JsonDocument.Parse(eventPayload))
        {
            var root = document.RootElement;
            Assert.True(root.GetProperty("type").GetString() is "log" or "pong");
        }

        var logs = await client.GetAsync("/api/v1/logs?account=acc");
        Assert.Equal(HttpStatusCode.OK, logs.StatusCode);
        using (var document = JsonDocument.Parse(await logs.Content.ReadAsStringAsync()))
        {
            var entries = document.RootElement.GetProperty("logs").EnumerateArray().ToArray();
            Assert.Contains(entries, entry =>
                entry.GetProperty("type").GetString() == "log" &&
                entry.GetProperty("message").GetString() == "hello sse");
        }

        var recent = await client.GetAsync("/api/v1/events/recent?limit=10");
        Assert.Equal(HttpStatusCode.OK, recent.StatusCode);

        Directory.Delete(directory, recursive: true);
    }
}
